using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
// The standalone DLL build doesn't run s&box's source generator, so tick subscription is declared by hand.
public sealed partial class VotvEventDirector : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// Host-authoritative VotV world events. The host picks and starts each one (ambient every 4–8 minutes, or
/// <c>votv_event</c>) and broadcasts its effects, so every player in the lobby gets the same event at the same moment:
/// a UFO crossing the sky, a base power flicker, an Ariral throwing a prop, and knocks or a distant call.
/// Effects are deterministic from the broadcast arguments (flicker pattern from a seed), so machines agree.
/// </summary>
[Title( "VotV Event Director" ), Category( "Voices of the Void" ), Icon( "auto_awesome" )]
public sealed partial class VotvEventDirector : Component
{
	public static readonly string[] Events = { "ufo", "flicker", "ariral", "spooky", "prank" };
	const float UfoSeconds = 25, FlickerSeconds = 6, MinAmbient = 240, MaxAmbient = 480;

	static readonly string[] UfoMeshes =
	{
		"mount://votv/meshes/grayprops/grayufo.vmdl", "mount://votv/meshes/grayprops/UFO.vmdl", "mount://votv/meshes/midasufo/midasufo.vmdl"
	};
	const string UfoHum = "/Game/audio/effects/signals/signal_ufo";
	static readonly string[] Giggles = { "/Game/audio/effects/g_laugh_1", "/Game/audio/effects/g_laugh_2", "/Game/audio/effects/g_laugh_3", "/Game/audio/effects/g_laugh_4", "/Game/audio/effects/ariral_purr" };
	static readonly string[] Knocks = { "/Game/audio/effects/metalDoorKnock_0", "/Game/audio/effects/metalDoorKnock_1", "/Game/audio/effects/metalDoorKnock_2" };
	static readonly string[] Calls =
	{
		"/Game/audio/effects/antibreather_gr_1", "/Game/audio/effects/antibreather_gr_2", "/Game/audio/effects/antibreather_gr_3",
		"/Game/audio/ambience/windHitMoan_1", "/Game/audio/ambience/windHitMoan_2", "/Game/audio/ambience/windHitMoan_3",
		"/Game/audio/ambience/ambCrow_1", "/Game/audio/ambience/ambCrow_2"
	};

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>The running event ("" when quiet), for UI and late joiners.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string ActiveEvent { get; set; } = "";
	/// <summary>Whether the host rolls an ambient event every few minutes (<c>votv_event off</c> / <c>on</c>).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool AmbientEvents { get; set; } = true;
	/// <summary>saveSlot.arirReputation, -100..100 (VotV's scale; <c>votv_ariral_rep</c> shows it as 0..100).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float ArirReputation { get; set; }
#pragma warning restore CS0618

	TimeUntil _nextAmbient, _eventEnds;
	TimeSince _sinceRequest = 10;
	readonly List<(TimeUntil At, string Sound, Vector3 Position, float Volume, float Distance)> _queue = new();

	sealed class Saucer
	{
		public GameObject Go;
		public SoundHandle Hum;
		public Vector3 From, To;
		public float Duration;
		public TimeSince Age;
	}

	sealed class Flicker
	{
		public float Duration;
		public int Seed, Step = -1;
		public bool Off;
		public TimeSince Age;
		public readonly List<(Light Light, Color Color)> Lights = new();
	}

	readonly List<Saucer> _saucers = new();
	Flicker _flicker;

	public static VotvEventDirector Find( Scene scene ) => scene.IsValid() ? scene.GetAllComponents<VotvEventDirector>().FirstOrDefault() : null;

	protected override void OnStart() => _nextAmbient = Game.Random.Float( MinAmbient, MaxAmbient );

	protected override void OnUpdate()
	{
		if ( Networking.IsHost ) { HostTick(); HostAriralTick(); }
		UpdateSaucers();
		UpdateFlicker();
	}

	void HostTick()
	{
		for ( var i = _queue.Count - 1; i >= 0; i-- )
		{
			if ( !(_queue[i].At <= 0) ) continue;
			var (_, sound, position, volume, distance) = _queue[i];
			_queue.RemoveAt( i );
			VotvAudio.PlayNetworked( sound, position, volume, 1, distance );
		}
		if ( ActiveEvent.Length > 0 && _eventEnds <= 0 ) ActiveEvent = "";
		if ( !(_nextAmbient <= 0) ) return;
		_nextAmbient = Game.Random.Float( MinAmbient, MaxAmbient );
		// Never stacked on another event, and only on the base map where they make sense.
		if ( AmbientEvents && ActiveEvent.Length == 0 && Players().Count > 0 && Scene.GetAllComponents<VotvReceiver>().Any() )
			HostStart( Events[Game.Random.Int( 0, Events.Length - 1 )] );
	}

	List<PlayerController> Players() => Scene.GetAllComponents<PlayerController>().Where( p => p.IsValid() && p.Active ).ToList();

	/// <summary>The middle of the base: its fixed consoles (portable drives excluded), else its doors, else the players.</summary>
	internal static Vector3 BaseCenter( Scene scene )
	{
		var points = scene.GetAllComponents<VotvComputer>().Where( c => c.Station != "Drive" ).Select( c => c.WorldPosition ).ToList();
		if ( points.Count == 0 ) points = scene.GetAllComponents<VotvDoor>().Select( d => d.WorldPosition ).ToList();
		if ( points.Count == 0 ) points = scene.GetAllComponents<PlayerController>().Select( p => p.WorldPosition ).ToList();
		return points.Count == 0 ? Vector3.Zero : points.Aggregate( Vector3.Zero, ( a, b ) => a + b ) / points.Count;
	}

	// ---------------------------------------------------------------- command

	/// <summary><c>votv_event [ufo|flicker|ariral|spooky|mannequin]</c> (random if empty); <c>votv_event off|on</c> toggles ambient events.</summary>
	[ConCmd( "votv_event" )]
	public static void Command( string name = "" )
	{
		if ( Find( Game.ActiveScene ) is not { } director )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_event: no VotV multiplayer systems here. Load a VotV map first." );
			return;
		}
		director.RequestEvent( (name ?? "").Trim().ToLowerInvariant() );
	}

	[Rpc.Host]
	public void RequestEvent( string name )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvEventDirector>()?.GetMethod( nameof( RequestEvent ) );
		if ( method == null ) { if ( Networking.IsHost ) HostRequest( name ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestEvent ), TypeName = typeof( VotvEventDirector ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostRequest( name )
		};
		__rpc_Wrapper( in wrapped, name ?? "" );
#else
		HostRequest( name );
#endif
	}

	void HostRequest( string name )
	{
		if ( !Networking.IsHost || name is not { Length: <= 32 } ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		void Reply( string message )
		{
			if ( VotvWorldSync.Find( Scene ) is { } sync ) sync.Tell( caller, message );
			else VotvShared.ShowToast( message );
		}
		if ( name is "off" or "on" )
		{
			AmbientEvents = name == "on";
			Reply( $"VotV ambient events {name}" );
			return;
		}
		// Every player may test events, but not spam them.
		if ( _sinceRequest < 2 ) return;
		_sinceRequest = 0;
		if ( name is "" or "random" ) name = Events[Game.Random.Int( 0, Events.Length - 1 )];
		if ( name == "mannequin_shift" ) name = "mannequin";
		if ( name != "mannequin" && !Events.Contains( name ) ) { Reply( $"Unknown event '{name}'. Try: {string.Join( ", ", Events )}, mannequin, off, on" ); return; }
		Reply( HostStart( name ) ? $"VotV event: {name}" : $"VotV event '{name}' found nothing to do here" );
	}

	/// <summary>Host: starts one event for the whole lobby. False if there was nothing to do (no props, doors or hidden spawn points).</summary>
	bool HostStart( string name )
	{
		var started = name switch
		{
			"ufo" => StartUfo(),
			"flicker" => StartFlicker(),
			"ariral" => StartAriral(),
			"spooky" => StartSpooky(),
			"mannequin" => GetComponent<VotvMannequinDirector>()?.TrySpawn() == true,
			"prank" => SummonArirPrank(),
			_ => false
		};
		if ( !started ) return false;
		ActiveEvent = name;
		_eventEnds = name switch { "ufo" => UfoSeconds, "flicker" => FlickerSeconds, _ => 4 };
		return true;
	}

	// ---------------------------------------------------------------- ufo

	bool StartUfo()
	{
		var center = BaseCenter( Scene );
		var heading = Rotation.FromYaw( Game.Random.Float( 0, 360 ) );
		var height = center.z + Game.Random.Float( 2600, 3600 );
		var from = (center - heading.Forward * 14000 + heading.Right * Game.Random.Float( -2500, 2500 )).WithZ( height );
		var to = (center + heading.Forward * 14000 + heading.Right * Game.Random.Float( -2500, 2500 )).WithZ( height + 600 );
		UfoFlyover( from, to, UfoSeconds );
		return true;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void UfoFlyover( Vector3 from, Vector3 to, float duration )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvEventDirector>()?.GetMethod( nameof( UfoFlyover ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( UfoFlyover ), TypeName = typeof( VotvEventDirector ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) }, Resume = () => SpawnSaucer( from, to, duration )
			};
			__rpc_Wrapper( in wrapped, from, to, duration );
			return;
		}
#endif
		SpawnSaucer( from, to, duration );
	}

	/// <summary>A local saucer every machine flies along the same line, glowing, with a hum (VotV's signal_ufo).</summary>
	void SpawnSaucer( Vector3 from, Vector3 to, float duration )
	{
		if ( duration is not (> 0 and <= 120) || _saucers.Count > 3 ) return;
		var go = new GameObject( true, "VotV sky UFO" ) { NetworkMode = NetworkMode.Never };
		go.WorldPosition = from;
		var body = new GameObject( go, true, "Hull" );
		var renderer = body.AddComponent<ModelRenderer>();
		var model = UfoMeshes.Select( m => Model.Load( m ) ).FirstOrDefault( m => m is { IsError: false } );
		if ( model is null )
		{
			// A glowing flattened disc when the pak's UFO meshes aren't available.
			model = Model.Load( "models/dev/sphere.vmdl" );
			var size = Vector3.Max( model.Bounds.Size, Vector3.One );
			body.LocalScale = new Vector3( 700 / size.x, 700 / size.y, 150 / size.z );
			renderer.Tint = new Color( .75f, 1f, .85f );
		}
		else body.LocalScale = 900 / MathF.Max( 1, MathF.Max( model.Bounds.Size.x, model.Bounds.Size.y ) );
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		var light = new GameObject( go, true, "Glow" ).AddComponent<PointLight>();
		(light.LightColor, light.Radius, light.Shadows) = (new Color( .55f, 1f, .7f ) * 8, 5000, false);
		var below = new GameObject( go, true, "Beam glow" ) { LocalPosition = Vector3.Down * 400 }.AddComponent<PointLight>();
		(below.LightColor, below.Radius, below.Shadows) = (new Color( .4f, .9f, .6f ) * 3, 3500, false);
		_saucers.Add( new Saucer { Go = go, Hum = VotvAudio.Loop( UfoHum, from, 0, 16000 ), From = from, To = to, Duration = duration, Age = 0 } );
	}

	void UpdateSaucers()
	{
		for ( var i = _saucers.Count - 1; i >= 0; i-- )
		{
			var s = _saucers[i];
			var t = s.Age / s.Duration;
			if ( t >= 1 || !s.Go.IsValid() )
			{
				RemoveSaucer( s );
				_saucers.RemoveAt( i );
				continue;
			}
			// A slow bob and spin, the way VotV's sky UFOs drift.
			var position = Vector3.Lerp( s.From, s.To, t ) + Vector3.Up * MathF.Sin( t * MathF.PI * 6 ) * 120;
			s.Go.WorldPosition = position;
			s.Go.WorldRotation = Rotation.FromYaw( t * 720 );
			if ( s.Hum != null )
			{
				s.Hum.Position = position;
				VotvAudio.SetLoopVolume( s.Hum, .9f * MathF.Min( 1, MathF.Min( t * 6, (1 - t) * 6 ) ) );
			}
		}
	}

	static void RemoveSaucer( Saucer s )
	{
		s.Hum?.Stop();
		if ( s.Go.IsValid() ) s.Go.Destroy();
	}

	// ---------------------------------------------------------------- power flicker

	bool StartFlicker()
	{
		PowerFlicker( BaseCenter( Scene ), FlickerSeconds, Game.Random.Int( 1, 1 << 30 ) );
		return true;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PowerFlicker( Vector3 center, float duration, int seed )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvEventDirector>()?.GetMethod( nameof( PowerFlicker ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( PowerFlicker ), TypeName = typeof( VotvEventDirector ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) }, Resume = () => BeginFlicker( center, duration, seed )
			};
			__rpc_Wrapper( in wrapped, center, duration, seed );
			return;
		}
#endif
		BeginFlicker( center, duration, seed );
	}

	void BeginFlicker( Vector3 center, float duration, int seed )
	{
		if ( duration is not (> 0 and <= 30) ) return;
		EndFlicker();
		_flicker = new Flicker { Duration = duration, Seed = seed, Age = 0 };
		// The map's own lights only ("PointLight light (ambLigh_3)", or its "Switched" holder): never torches, desk
		// indicators or alarms, whose colour their owners set and a restore would clobber.
		static bool MapLight( GameObject go ) => go.Name.Contains( " light (", StringComparison.Ordinal )
			|| go.Parent?.Name.Contains( " light (", StringComparison.Ordinal ) == true;
		foreach ( var light in Scene.GetAllComponents<Light>() )
			if ( light.WorldPosition.Distance( center ) < 2600 && MapLight( light.GameObject ) )
				_flicker.Lights.Add( (light, light.LightColor) );
		VotvAudio.Play( "power_down", center, .9f, 1, 3000 );
	}

	/// <summary>Deterministic per step, so every machine shows the same pattern from the same seed.</summary>
	static int Hash( int seed, int step ) => (int)((uint)(seed * 73856093 ^ step * 19349663 ^ (step << 7)) % 100);

	void UpdateFlicker()
	{
		if ( _flicker is not { } f ) return;
		if ( f.Age >= f.Duration ) { EndFlicker(); return; }
		var step = (int)(f.Age / .08f);
		if ( step == f.Step ) return;
		f.Step = step;
		// Mostly dark at first, then sputtering back.
		var off = Hash( f.Seed, step ) < (f.Age < 1.5f ? 75 : 40);
		var dim = off ? .02f : Hash( f.Seed, step + 5000 ) < 30 ? .35f : 1f;
		foreach ( var (light, color) in f.Lights )
			if ( light.IsValid() ) light.LightColor = color * dim;
		if ( off != f.Off && f.Lights.Count > 0 && Hash( f.Seed, step + 9000 ) < 35 )
		{
			var (light, _) = f.Lights[Hash( f.Seed, step + 12000 ) % f.Lights.Count];
			if ( light.IsValid() ) VotvAudio.Play( off ? "shock" : "/Game/audio/effects/lightBuzzclick", light.WorldPosition, .55f, 1, 900 );
		}
		f.Off = off;
	}

	void EndFlicker()
	{
		if ( _flicker is not { } f ) return;
		_flicker = null;
		foreach ( var (light, color) in f.Lights )
			if ( light.IsValid() ) light.LightColor = color;
		if ( f.Lights.FirstOrDefault().Light is { } any && any.IsValid() ) VotvAudio.Play( "breaker_on", any.WorldPosition, .7f, 1, 2500 );
	}

	// ---------------------------------------------------------------- ariral prank

	/// <summary>Host: a small loose prop near a player (outdoors first) is lobbed at them, with a whoosh and a giggle.</summary>
	bool StartAriral()
	{
		var players = Players();
		if ( players.Count == 0 ) return false;
		bool Outdoors( PlayerController p ) => !Scene.Trace.Ray( p.EyePosition, p.EyePosition + Vector3.Up * 4000 ).IgnoreGameObjectHierarchy( p.GameObject ).Run().Hit;
		var outside = players.Where( Outdoors ).ToList();
		var pool = outside.Count > 0 ? outside : players;
		var target = pool[Game.Random.Int( 0, pool.Count - 1 )];
		var at = target.WorldPosition;

		var prop = Scene.GetAllComponents<Rigidbody>()
			.Where( b => b.IsValid() && b.Active && b.MotionEnabled && !b.IsProxy && b.PhysicsBody.IsValid() && b.Mass <= 40
				&& !b.GameObject.Tags.Has( VotvNpcSync.NpcTag ) && !b.GetComponentInParent<PlayerController>().IsValid()
				&& !b.GetComponentInParent<VotvAtv>().IsValid() && b.WorldPosition.Distance( at ) is > 120 and < 1100 )
			.OrderBy( _ => Game.Random.Float() ).FirstOrDefault();
		if ( prop is null )
		{
			// Nothing to throw: only the giggle, somewhere just behind them.
			var behind = at - Rotation.FromYaw( target.EyeAngles.yaw ).Forward * 300 + Vector3.Up * 50;
			VotvAudio.PlayNetworked( Giggles[Game.Random.Int( 0, Giggles.Length - 1 )], behind, 1, 1, 1500 );
			return true;
		}

		var from = prop.WorldPosition;
		var aim = target.EyePosition - Vector3.Up * 20 - from;
		var flat = aim.WithZ( 0 );
		var direction = flat.Length > 1 ? flat.Normal : Vector3.Forward;
		prop.Sleeping = false;
		prop.Velocity = direction * Math.Clamp( flat.Length * 1.1f, 250, 600 ) + Vector3.Up * Math.Clamp( 250 + aim.z * .8f, 150, 500 );
		prop.AngularVelocity = new Vector3( Game.Random.Float( -6, 6 ), Game.Random.Float( -6, 6 ), Game.Random.Float( -6, 6 ) );
		VotvAudio.PlayNetworked( "throw", from, 1, .8f, 1200 );
		VotvAudio.PlayNetworked( Giggles[Game.Random.Int( 0, Giggles.Length - 1 )], from - direction * 120 + Vector3.Up * 60, .9f, 1, 1500 );
		_queue.Add( (1f, "panel_clink", at, .8f, 900) );
		return true;
	}

	// ---------------------------------------------------------------- knocks and distant calls

	bool StartSpooky()
	{
		var center = BaseCenter( Scene );
		var doors = Scene.GetAllComponents<VotvGarageDoor>().Select( g => g.WorldPosition )
			.Concat( Scene.GetAllComponents<VotvDoor>().Where( d => d.Key?.Contains( "base", StringComparison.OrdinalIgnoreCase ) == true
				|| d.Key?.Contains( "front", StringComparison.OrdinalIgnoreCase ) == true ).Select( d => d.WorldPosition ) )
			.Where( p => p.Distance( center ) < 4000 ).ToList();
		if ( doors.Count == 0 ) doors = Scene.GetAllComponents<VotvDoor>().OrderBy( d => d.WorldPosition.Distance( center ) ).Take( 3 ).Select( d => d.WorldPosition ).ToList();

		if ( doors.Count > 0 && Game.Random.Float() < .55f )
		{
			// Three loud knocks, a pause, then two more.
			var door = doors[Game.Random.Int( 0, doors.Count - 1 )];
			foreach ( var delay in new[] { 0f, .55f, 1.1f, 2.6f, 3.1f } )
				_queue.Add( (delay, Knocks[Game.Random.Int( 0, Knocks.Length - 1 )], door, 1.4f, 2600) );
			return true;
		}

		var players = Players();
		if ( players.Count == 0 ) return false;
		var listener = players[Game.Random.Int( 0, players.Count - 1 )].WorldPosition;
		var heading = Rotation.FromYaw( Game.Random.Float( 0, 360 ) );
		var far = listener + heading.Forward * Game.Random.Float( 1800, 2600 ) + Vector3.Up * 200;
		_queue.Add( (0f, Calls[Game.Random.Int( 0, Calls.Length - 1 )], far, 1.5f, 6000) );
		_queue.Add( (3.2f, Calls[Game.Random.Int( 0, Calls.Length - 1 )], far + heading.Right * 500, 1.3f, 6000) );
		return true;
	}

	// ---------------------------------------------------------------- ariral reputation, pranks and offerings (docs §3)

	/// <summary>list_events ariralPrank rows as (day, hour, minute).</summary>
	static readonly (int Day, int Hour, int Minute)[] PrankRows =
	{
		(8, 6, 0), (13, 17, 25), (15, 22, 0), (16, 23, 0), (17, 19, 13), (18, 2, 0), (19, 2, 0), (20, 18, 0),
		(21, 20, 0), (22, 21, 27), (24, 3, 30), (26, 1, 11), (28, 0, 11), (31, 2, 33), (33, 1, 44), (35, 3, 33)
	};

	/// <summary>saveSlot.arirPranks_* by tier (repeats are weight).</summary>
	static readonly string[][] PrankPools =
	{
		W( "arirFollower", ("poisonFood", 6), ("expDrive", 5), "begos", "gascans", "atvExplode", "bombBox", "trashBase", "oil", ("arirGraff_1", 2), "trashPiles",
			("rockThrow", 2), ("alienJump", 2), ("hillRoller", 2), "fakeGrays", "paperGray", "mann", "console", "keypadGuess", "alienSounds" ),
		W( "bedEvent", "susArir", "vehtp", "agrav", "oil", ("expDrive", 2), ("rockThrow", 2), ("alienJump", 2), ("hillRoller", 2), ("arirGraff_1", 2), "trashPiles",
			("paperGray", 2), ("keypadGuess", 2), "falseEnter", "fakeGrays", "vent", "mann", "crys", "console", "lightswitch", "alienSounds" ),
		W( "keypadGuess" ),
		W( ("food", 2), ("drive", 2), "rockThrow", "hillRoller", ("alienJump", 2), "mann", "arirGraff_1", "arirGraff_2", ("paperGray", 2), "falseEnter", "fakeGrays",
			"crys", "lightswitch", "keypadGuess" ),
		W( ("food", 6), ("drive", 6), "atvFuel", "atvFix", "cookiebox", "vaccine", "arirGraff_0", "arirGraff_1", "arirGraff_2", "arirGraff_3", "arirGraff_4",
			"arirGraff_5", "arirGraff_6", "treehouseSleep", "keypadGuess", "alienJump" ),
	};

	static string[] W( params object[] entries ) => entries.SelectMany( e => e is ValueTuple<string, int> t ? Enumerable.Repeat( t.Item1, t.Item2 ) : new[] { (string)e } ).ToArray();

	/// <summary>
	/// The pool entries this port can run: arirFollower; susArir (a stalking follower), falseEnter (one that opens a base
	/// door) and lightswitch (one that flips the corridor lights) are inferred stand-ins for events whose internals weren't
	/// recovered; rockThrow is the prop lob; alienSounds the outsideAlien calls.
	/// </summary>
	static readonly HashSet<string> Runnable = new() { "arirFollower", "susArir", "falseEnter", "lightswitch", "rockThrow", "alienSounds", "trashPiles" };

	readonly List<string>[] _pools = PrankPools.Select( p => p.ToList() ).ToArray();
	readonly HashSet<string> _firedStory = new( StringComparer.OrdinalIgnoreCase );
	int _lastClock = -1;
	TimeUntil _shrimpEater = 15, _treehouseTick = 10, _agravEnds;
	bool _agravActive;
	int _treehouseScans;
	Vector3? _lastShrimpEaten;
	GameObject _treehouse;
	readonly Dictionary<Rigidbody, Vector3> _camp = new();

	public List<string> ExportFiredStory() => _firedStory.ToList();
	public void ImportFiredStory( IEnumerable<string> fired )
	{
		if ( !Networking.IsHost ) return;
		_firedStory.Clear();
		if ( fired != null ) foreach ( var s in fired ) if ( !string.IsNullOrWhiteSpace( s ) ) _firedStory.Add( s );
		_lastClock = VotvDayNight.Find( Scene ) is { } clock ? StoryMinute( clock ) : -1;
		_queue.Clear();
		_agravActive = false;
		ActiveEvent = "";
	}

	static int StoryMinute( VotvDayNight clock ) => Math.Max( 0, clock.DayNumber ) * 1440 + (int)(clock.TimeOfDay * 1440);

	[ConCmd( "votv_story" )]
	public static void StoryCommand( string id = "" )
	{
		var dir = Find( Game.ActiveScene );
		if ( !dir.IsValid() || !Networking.IsHost ) { VotvShared.ShowToast( "Host-only: load a VotV map first." ); return; }
		if ( string.IsNullOrWhiteSpace( id ) )
		{
			var list = VotvPropCatalog.Catalog?.StoryEvents.Select( e => $"{e.Id}[d{e.Day}]" ).Take( 18 ) ?? Array.Empty<string>();
			VotvShared.ShowToast( $"Story events: {string.Join( ", ", list )}..." );
			return;
		}
		dir.HostFireStoryEvent( id.Trim() );
	}

	/// <summary>Host: lib.addAriralRep, broadcast to everyone through the synced value.</summary>
	internal void HostAddArirRep( float r )
	{
		if ( Networking.IsHost ) ArirReputation = VotvAriral.AddRep( ArirReputation, r );
	}

	void HostAriralTick()
	{
		// Drive all 69 dated story-day rows from list_events as the shared VotvDayNight clock passes them.
		if ( VotvDayNight.Find( Scene ) is { HasBase: true } clock )
		{
			var now = StoryMinute( clock );
			if ( _lastClock >= 0 && now > _lastClock )
			{
				var story = VotvPropCatalog.Catalog?.StoryEvents;
				if ( story is { Count: > 0 } )
				{
					foreach ( var ev in story )
					{
						if ( ev.AtMinute > now ) break;
						if ( ev.AtMinute > _lastClock && _firedStory.Add( ev.Id ) )
							HostFireStoryEvent( ev.Id, ev.SpecialTrigger );
					}
				}
				else if ( PrankRows.Any( r => r.Day * 1440 + r.Hour * 60 + r.Minute is var at && at > _lastClock && at <= now ) )
					SummonArirPrank();
			}
			_lastClock = now;
		}
		if ( _agravActive )
		{
			// Low-gravity pulse: gently lift loose rigidbodies around Alpha Base for 25s.
			var center = BaseCenter( Scene );
			foreach ( var rb in Scene.GetAllComponents<Rigidbody>() )
			{
				if ( !rb.IsValid() || !rb.MotionEnabled || rb.Mass > 80f || rb.WorldPosition.Distance( center ) > 1200f ) continue;
				rb.Sleeping = false;
				rb.Velocity += Vector3.Up * (560f * Time.Delta);
			}
			if ( _agravEnds <= 0 ) { _agravActive = false; ActiveEvent = ""; }
		}
		if ( _shrimpEater <= 0 )
		{
			_shrimpEater = 15;
			ShrimpEater();
		}
		if ( _treehouseTick <= 0 )
		{
			_treehouseTick = 10;
			Treehouse();
		}
	}

	/// <summary>Executes any of VotV's 69 list_events story-day rows (host only).</summary>
	internal void HostFireStoryEvent( string id, string specialTrigger = "" )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( id ) ) return;
		var key = id.ToLowerInvariant();
		var center = BaseCenter( Scene );
		var recv = VotvReceiver.Of( Scene );

		if ( specialTrigger.Equals( "ariralPrank", StringComparison.OrdinalIgnoreCase ) || key.StartsWith( "aririnteraction" ) )
		{
			SummonArirPrank();
			return;
		}

		switch ( key )
		{
			case "starrain":
				ActiveEvent = "starRain"; _eventEnds = 45;
				for ( var i = 0; i < 6; i++ ) _queue.Add( (i * 5f, "/Game/audio/ambience/windHitMoan_1", center + Vector3.Up * 600, .7f, 6000) );
				recv?.HostStoryMail( "Meteor Shower", "Dr. Kel, expect unusual atmospheric streaks tonight. Keep an eye on the sky!" );
				VotvShared.ShowToast( "Event: Meteor shower overhead..." );
				break;
			case "solar":
				ActiveEvent = "solar"; _eventEnds = 40;
				StartFlicker();
				VotvWeather.Find( Scene )?.RequestWeather( "clear", true );
				recv?.HostStoryMail( "SOLAR FLARE ALERT", "WARNING: Extreme solar anomaly detected. Stay indoors away from direct sunlight until it passes." );
				VotvShared.ShowToast( "⚠ Solar anomaly! Stay indoors!" );
				break;
			case "ventcrawler" or "ventknocker":
				ActiveEvent = key; _eventEnds = 20;
				for ( var i = 0; i < 5; i++ ) _queue.Add( (i * 2.2f, Knocks[i % Knocks.Length], center + Vector3.Up * 110 + Vector3.Random.WithZ( 0 ) * 140, .85f, 1600) );
				break;
			case "break_romeosierra":
				recv?.HostBreakDishByName( "Romeo" );
				recv?.HostBreakDishByName( "Sierra" );
				recv?.HostStoryMail( "Dish Outage", "Sensors show Romeo and Sierra went offline simultaneously. Please check them." );
				break;
			case "break_victor" or "break_victor2":
				recv?.HostBreakDishByName( "Victor" );
				recv?.HostStoryMail( "Victor Offline", "Satellite Victor just dropped off the array." );
				break;
			case "arirsignal" or "picsignal" or "enasus" or "enacros" or "piramid_sig":
				recv?.HostInjectStorySignal( key );
				recv?.HostStoryMail( "Priority Signal", $"Automated monitor picked up an anomalous transmission ({id}). Triangulate and download ASAP." );
				break;
			case "arirship":
				StartUfo();
				VotvAdvancements.Record( Scene, "arirShipEvent", 1 );
				VotvShared.ShowToast( "An alien craft is passing directly over the base!" );
				break;
			case "wisps":
				ActiveEvent = "wisps"; _eventEnds = 50;
				VotvAudio.PlayNetworked( "/Game/audio/ambience/windHitMoan_2", center, .85f, .8f, 5000 );
				recv?.HostStoryMail( "Strange Lights", "Stay inside tonight. Yellow lights have been sighted moving through the perimeter forest." );
				break;
			case "agrav":
				ActiveEvent = "agrav"; _agravActive = true; _agravEnds = 25; _eventEnds = 25;
				StartFlicker();
				VotvAudio.PlayNetworked( UfoHum, center, .95f, .7f, 4000 );
				VotvShared.ShowToast( "⚠ Gravity anomaly detected around Alpha Base!" );
				break;
			case "obelisk":
				ActiveEvent = "obelisk"; _eventEnds = 35;
				VotvAudio.PlayNetworked( "/Game/audio/effects/explosion_Cue", center + Vector3.Forward * 300, 1.1f, .65f, 5000 );
				StartFlicker();
				recv?.HostStoryMail( "Impact Detected", "Seismic sensors registered a massive metallic impact right outside Alpha Root Base!" );
				break;
			case "piramid":
				ActiveEvent = "piramid"; _eventEnds = 45;
				StartUfo();
				VotvAdvancements.Record( Scene, "piramid", 1 );
				recv?.HostStoryMail( "MASSIVE CONTACT", "Radar is overwhelmed. Something enormous just arrived above the valley." );
				break;
			case "fallbody_0" or "fallbody_1" or "fallcar_0":
				ActiveEvent = key; _eventEnds = 20;
				VotvAudio.PlayNetworked( "/Game/audio/effects/explosion_Cue", center + Vector3.Up * 400, .9f, .85f, 4000 );
				VotvPropCatalog.Spawn( key.Contains( "car" ) ? "tire" : "mannequin", center + Vector3.Up * 700 + Vector3.Random.WithZ( 0 ) * 220, Rotation.Random, Vector3.Down * 400 );
				break;
			case "graysforest" or "graystank" or "boarwar" or "tentacleballs" or "borgrozital" or "rozitalhole":
				ActiveEvent = key; _eventEnds = 45;
				StartUfo();
				StartFlicker();
				VotvAdvancements.Record( Scene, "rozShip", 1 );
				recv?.HostStoryMail( "Perimeter Alert", $"Multiple unknown signatures detected in the forest ({id}). Exercise extreme caution." );
				break;
			case "call0":
				ActiveEvent = "call0"; _eventEnds = 30;
				recv?.HostStoryMail( "Final Transmission", "Dr. Kel, your 47-day research tour at Dunkeltaler Array is complete. Thank you for your service." );
				VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", center, .85f, 1f, 3000 );
				break;
			default:
				// Remaining story beats (picnic, treehouse_0..5, arirSat_0..2, looker_*, salt, cookier, soltoClean, etc.)
				StartSpooky();
				break;
		}
	}

	/// <summary>
	/// trigger_eventer.summonArirPrank: a random entry from the tier's pool runs and leaves the pool. Only runnable entries
	/// are drawn; a pool with none left refills (VotV's saved pool just empties).
	/// </summary>
	bool SummonArirPrank()
	{
		var tier = VotvAriral.Tier( ArirReputation );
		var pool = _pools[tier];
		if ( !pool.Any( Runnable.Contains ) ) { pool.Clear(); pool.AddRange( PrankPools[tier] ); }
		var runnable = Enumerable.Range( 0, pool.Count ).Where( i => Runnable.Contains( pool[i] ) ).ToList();
		if ( runnable.Count == 0 ) return false;
		var index = runnable[Game.Random.Int( 0, runnable.Count - 1 )];
		var name = pool[index];
		pool.RemoveAt( index );
		return name switch
		{
			"arirFollower" => SpawnFollower( VotvAriral.Mode.Prank ),
			"susArir" => SpawnFollower( VotvAriral.Mode.Stalk ),
			"falseEnter" => SpawnFollower( VotvAriral.Mode.Door ),
			"lightswitch" => SpawnFollower( VotvAriral.Mode.Lights ),
			"rockThrow" => StartAriral(),
			"alienSounds" => AlienSounds(),
			"trashPiles" => TrashPiles(),
			_ => false
		};
	}

	/// <summary>
	/// event_trashPiles: garbage clumps (random chipType 0-2: metal, paper, plastic) thrown into the base through its two
	/// entrances at 50-200 cm/s; each lands and settles as a pile.
	/// </summary>
	bool TrashPiles()
	{
		if ( (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount) is not { } mount ) return false;
		var ball = mount.MountUrl( VotvGarbagePile.BallMesh, ".vmdl" );
		var collider = mount.MountUrl( VotvGarbagePile.ColliderMesh, ".vmdl" );
		var entries = new[] { new Vector3( -1528, -1341, 6463 ) * UnrealSpace.Scale, new Vector3( 224, -701, 6356 ) * UnrealSpace.Scale };
		var spawned = 0;
		for ( var i = 0; i < 21; i++ )
		{
			var type = Game.Random.Int( 0, 2 );
			var at = entries[i % 2] + new Vector3( Game.Random.Float( -8, 8 ), Game.Random.Float( -8, 8 ), Game.Random.Float( 0, 8 ) );
			var transform = new Transform( at, Rotation.FromYaw( Game.Random.Float( 0, 360 ) ), new Vector3( 1.25f, 1.25f, 1.05f ) );
			var pile = VotvGarbagePile.Create( null, $"Trash pile (event) {i}", transform, mount.MountUrl( Unreal.ActorRules.ChipPileMesh( type ), ".vmdl" ), ball, collider,
				null, Unreal.ActorRules.ChipPileName( type ), "event_trashPiles", asBall: true );
			if ( pile is null ) continue;
			pile.LaunchVelocity = Vector3.Random.WithZ( 0 ).Normal * Game.Random.Float( 50, 200 ) * UnrealSpace.Scale + Vector3.Up * 20;
			if ( Networking.IsActive ) pile.GameObject.NetworkSpawn();
			spawned++;
		}
		return spawned > 0;
	}

	/// <summary>One cloaked visitor at a time, on a random player.</summary>
	bool SpawnFollower( VotvAriral.Mode mode )
	{
		var players = Players();
		if ( players.Count == 0 || Scene.GetAllComponents<VotvAriral>().Any() ) return false;
		return VotvAriral.HostSpawn( Scene, mode, players[Game.Random.Int( 0, players.Count - 1 )] ).IsValid();
	}

	bool AlienSounds()
	{
		var players = Players();
		if ( players.Count == 0 ) return false;
		var at = players[Game.Random.Int( 0, players.Count - 1 )].WorldPosition + Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward * Game.Random.Float( 900, 1500 ) + Vector3.Up * 80;
		var calls = VotvAriral.Vocals;
		_queue.Add( (0f, calls[Game.Random.Int( 0, calls.Length - 1 )], at, 1.4f, 3500) );
		_queue.Add( (Game.Random.Float( 2, 4 ), calls[Game.Random.Int( 0, calls.Length - 1 )], at + Vector3.Up * 40, 1.2f, 3500) );
		return true;
	}

	/// <summary>
	/// shrimpEaterMaster, every 15 s: by tier 2 / 1 + 50% / 1 / 50% / 0 attempts at a shrimp nearest the last one it ate,
	/// only after day 10 and only ≥ 10000 cm from every player (so never seen). Plays eat; the shrimp is gone.
	/// shortcut: the 0–60 °C and underwater tests are skipped (no prop temperature here); no shrimp_e leftover.
	/// </summary>
	void ShrimpEater()
	{
		if ( (VotvDayNight.Find( Scene )?.DayNumber ?? 0) <= 10 ) return;
		var tier = VotvAriral.Tier( ArirReputation );
		var attempts = tier switch { 0 => 2, 1 => 1 + (Game.Random.Float() < .5f ? 1 : 0), 2 => 1, 3 => Game.Random.Float() < .5f ? 1 : 0, _ => 0 };
		if ( attempts == 0 ) return;
		var players = Players();
		var shrimps = Scene.GetAllComponents<VotvPropMeta>().Select( m => m.GetComponentInParent<Rigidbody>()?.GameObject ?? m.GameObject ).Distinct().Where( go => go.IsValid() && !go.IsProxy && VotvAriral.IsShrimp( go )
			&& !go.GetComponentInParent<PlayerController>().IsValid() && players.All( p => p.WorldPosition.Distance( go.WorldPosition ) >= 10000 * UnrealSpace.Scale ) ).ToList();
		var from = _lastShrimpEaten ?? BaseCenter( Scene );
		foreach ( var shrimp in shrimps.OrderBy( s => s.WorldPosition.Distance( from ) ).Take( attempts ) )
		{
			_lastShrimpEaten = shrimp.WorldPosition;
			VotvAudio.PlayNetworked( VotvAriral.EatSound, shrimp.WorldPosition, 1, 1, 1500 );
			shrimp.Destroy();
		}
	}

	/// <summary>
	/// The treehouse: every 60 s, with every player > 5000 cm away, it consumes the offerings in its eaterRadius (r1500 at
	/// local 520,0,265): shrimp +5, other food +0.5, poo -25. Taking things out of its antiStealer r500 within 5000 cm of it
	/// costs -15 and sends an arirSlapper after the thief (§3.5, inferred: the guarded-item penalty of a foodbox); the item
	/// goes back home.
	/// </summary>
	void Treehouse()
	{
		const float Cm = UnrealSpace.Scale;
		if ( !_treehouse.IsValid() )
		{
			// Only the main map has one; look a few times while it streams in, then give up.
			if ( _treehouseScans > 6 ) return;
			_treehouseScans++;
			_treehouse = Scene.GetAllObjects( true ).FirstOrDefault( g => g.Name.StartsWith( "treehouse", StringComparison.OrdinalIgnoreCase ) );
			if ( !_treehouse.IsValid() ) return;
		}
		var home = _treehouse.WorldPosition;
		var players = Players();
		var bodies = Scene.GetAllComponents<Rigidbody>().Where( b => b.IsValid() && !b.IsProxy && b.MotionEnabled && b.WorldPosition.Distance( home ) < 2000 * Cm ).ToList();

		foreach ( var (body, origin) in _camp.ToList() )
		{
			if ( !body.IsValid() ) { _camp.Remove( body ); continue; }
			if ( body.WorldPosition.Distance( home ) <= 500 * Cm ) continue;
			_camp.Remove( body );
			var thief = players.Where( p => p.WorldPosition.Distance( home ) < 5000 * Cm ).OrderBy( p => p.WorldPosition.Distance( body.WorldPosition ) ).FirstOrDefault();
			if ( !thief.IsValid() ) { body.WorldPosition = origin; continue; }
			HostAddArirRep( -15 );
			if ( !Scene.GetAllComponents<VotvAriral>().Any( a => a.Behaviour == VotvAriral.Mode.Slap ) )
				VotvAriral.HostSpawn( Scene, VotvAriral.Mode.Slap, thief, home + Vector3.Up * 80 * Cm );
			body.WorldPosition = origin;
			body.Velocity = Vector3.Zero;
		}
		foreach ( var body in bodies )
			if ( body.WorldPosition.Distance( home ) <= 500 * Cm && !_camp.ContainsKey( body ) ) _camp[body] = body.WorldPosition;

		if ( ++_treehouseScans % 6 != 0 || players.Any( p => p.WorldPosition.Distance( home ) <= 5000 * Cm ) ) return;
		var eater = home + _treehouse.WorldRotation * new Vector3( 520, 0, 265 ) * Cm;
		foreach ( var body in bodies.Where( b => b.WorldPosition.Distance( eater ) < 1500 * Cm ) )
		{
			var go = body.GameObject;
			float r = VotvAriral.IsShrimp( go ) ? 5 : VotvAriral.IsPoo( go ) ? -25 : VotvAriral.IsFood( go ) ? .5f : 0;
			if ( r == 0 ) continue;
			HostAddArirRep( r );
			_camp.Remove( body );
			VotvAudio.PlayNetworked( VotvAriral.EatSound, body.WorldPosition, 1, 1, 1500 );
			go.Destroy();
		}
	}

	/// <summary>Host → everyone: player.punch lands on the victim's own machine; every machine hears the impact.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PunchPlayer( Guid player, Vector3 velocity, float damage, bool knockdown, string sound )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvEventDirector>()?.GetMethod( nameof( PunchPlayer ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( PunchPlayer ), TypeName = typeof( VotvEventDirector ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) },
				Resume = () => VotvAriral.ApplyPunch( Scene, player, velocity, damage, knockdown, sound )
			};
			__rpc_Wrapper( in wrapped, player, velocity, damage, knockdown, sound );
			return;
		}
#endif
		VotvAriral.ApplyPunch( Scene, player, velocity, damage, knockdown, sound ?? "" );
	}

	void StopAll()
	{
		foreach ( var s in _saucers ) RemoveSaucer( s );
		_saucers.Clear();
		EndFlicker();
	}

	protected override void OnDisabled() => StopAll();
	protected override void OnDestroy() => StopAll();
}
