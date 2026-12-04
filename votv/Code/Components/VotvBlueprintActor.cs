using System;
using System.Globalization;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvBlueprintActor : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A placed VotV actor whose Blueprint runs in the mount's Kismet VM (docs/blueprint-translation.md). Only the host runs
/// bytecode (<see cref="VotvKismet"/>); engine shims write <see cref="Effects"/>, which every peer applies to the bound
/// <see cref="Targets"/>, and one-shot sounds go out through <see cref="Fx"/>.
/// </summary>
[Title( "VotV Blueprint Actor" ), Category( "Voices of the Void" ), Icon( "memory" )]
public sealed partial class VotvBlueprintActor : Component, Component.IPressable
{
	/// <summary>Pak path of the actor's Blueprint class, e.g. VotV/Content/objects/lightswitch.</summary>
	[Property] public string ClassPath { get; set; }
	/// <summary>The placed actor's export name in the map (console commands and cross-actor references use it).</summary>
	[Property] public string ActorName { get; set; }

	/// <summary>The map's pak path and the actor's 1-based export index: the host seeds the instance vars from its placed properties.</summary>
	[Property] public string MapPath { get; set; }
	[Property] public int Export { get; set; }

	// The built scene is serialized and loaded back, so bindings are plain parallel lists (as VotvLightSwitch.Lights is).
	/// <summary>SCS component variables, bound at build on every peer to <see cref="TargetObjects"/> (a mesh's object, a light holder).</summary>
	[Property] public List<string> TargetVars { get; set; } = new();
	[Property] public List<GameObject> TargetObjects { get; set; } = new();
	/// <summary>Authored Unreal intensity per bound light (0 otherwise); SetIntensity scales the built light by value / authored.</summary>
	[Property] public List<float> TargetIntensity { get; set; } = new();
	/// <summary>The component's RelativeLocation as placed (Unreal cm): K2_SetRelativeLocation moves the target by the difference.</summary>
	[Property] public List<Vector3> TargetRelative { get; set; } = new();
	/// <summary>Shape components: half extent (Unreal cm, the target's local axes); zero for the rest. Overlap-bound ones are host sensors.</summary>
	[Property] public List<Vector3> TargetExtent { get; set; } = new();
	/// <summary>Audio components: "path|volume|pitch" of the template's sound; empty for the rest.</summary>
	[Property] public List<string> TargetSound { get; set; } = new();
	/// <summary>The placed actor's Unreal world matrix (UMatrix rows and translation, 12 floats): its pose for transform reads.</summary>
	[Property] public List<float> ActorMatrix { get; set; } = new();
	/// <summary>The component's RelativeRotation as placed (Unreal pitch, yaw, roll): <c>.rot</c> turns the target by the difference.</summary>
	[Property] public List<Vector3> TargetRotation { get; set; } = new();
	/// <summary>Every placed scene component's variable and Unreal world matrix (12 floats each, as ActorMatrix): the pose of a component with no bound object.</summary>
	[Property] public List<string> PartVars { get; set; } = new();
	[Property] public List<float> PartWorld { get; set; } = new();
	/// <summary>
	/// Each target's local pose as built (after the map re-hangs parts on pivots): <c>.pos</c>/<c>.rot</c> offset from it. A late
	/// joiner's network snapshot can already carry a moved pivot, so the rest is never read from the live object.
	/// </summary>
	[Property] public List<Vector3> TargetRestPos { get; set; } = new();
	[Property] public List<Rotation> TargetRestRot { get; set; } = new();

	/// <summary>Map build, after every target is parented: records <see cref="TargetRestPos"/> and <see cref="TargetRestRot"/>.</summary>
	internal void RecordRest()
	{
		TargetRestPos = TargetObjects.Select( o => o.IsValid() ? o.LocalPosition : Vector3.Zero ).ToList();
		TargetRestRot = TargetObjects.Select( o => o.IsValid() ? o.LocalRotation : Rotation.Identity ).ToList();
	}

	internal void Bind( string component, GameObject go, float authoredIntensity = 0, WorldData.Part part = null )
	{
		TargetVars.Add( component );
		TargetObjects.Add( go );
		TargetIntensity.Add( authoredIntensity );
		TargetRelative.Add( part?.Relative is { Length: 3 } r ? new Vector3( r[0], r[1], r[2] ) : Vector3.Zero );
		TargetRotation.Add( part?.Rotation is { Length: 3 } q ? new Vector3( q[0], q[1], q[2] ) : Vector3.Zero );
		TargetExtent.Add( part?.Extent is { Length: 3 } e ? new Vector3( e[0], e[1], e[2] ) : Vector3.Zero );
		TargetSound.Add( part?.Sound is { Length: > 0 } snd ? FormattableString.Invariant( $"{snd}|{part.Volume}|{part.Pitch}" ) : "" );
	}

	static T At<T>( List<T> list, int i ) => i >= 0 && i < list.Count ? list[i] : default;

	/// <summary>Host: the component's placed RelativeLocation in Unreal cm (seeds the VM's @RelativeLocation).</summary>
	internal float[] RelativeOf( string component ) => IndexOf( component ) is var i and >= 0 && i < TargetRelative.Count ? new[] { TargetRelative[i].x, TargetRelative[i].y, TargetRelative[i].z } : null;

	/// <summary>Host: the component's placed RelativeRotation (seeds the VM's @RelativeRotation).</summary>
	internal float[] RotationOf( string component ) => IndexOf( component ) is var i and >= 0 && i < TargetRotation.Count ? new[] { TargetRotation[i].x, TargetRotation[i].y, TargetRotation[i].z } : null;

	/// <summary>Host: a shape's placed half extent (Unreal cm), or null.</summary>
	internal float[] ExtentOf( string component ) => IndexOf( component ) is var i and >= 0 && i < TargetExtent.Count && TargetExtent[i] != Vector3.Zero ? new[] { TargetExtent[i].x, TargetExtent[i].y, TargetExtent[i].z } : null;

	/// <summary>
	/// Host: a component's world transform as a UE FTransform (K2_GetComponentToWorld, GetForwardVector, GetScaledBoxExtent):
	/// its bound object as it is now; else its placed world matrix, carried along when the actor moved; else the actor's pose.
	/// </summary>
	internal float[] ComponentPose( string component )
	{
		if ( Target( component ) is { } go ) return VotvKismet.UeTransform( go.WorldTransform );
		var i = PartVars.FindIndex( v => string.Equals( v, component, StringComparison.OrdinalIgnoreCase ) );
		if ( i < 0 || PartWorld.Count < (i + 1) * 12 ) return (float[])(Instance?.Pose?.Invoke() ?? UePose).Clone();
		var w = PartWorld.GetRange( i * 12, 12 );
		var placed = VotvMap.ToTransform( new UMatrix { M00 = w[0], M01 = w[1], M02 = w[2], M10 = w[3], M11 = w[4], M12 = w[5], M20 = w[6], M21 = w[7], M22 = w[8], TX = w[9], TY = w[10], TZ = w[11] } );
		return VotvKismet.UeTransform( _rest.TryGetValue( GameObject, out var rest ) ? GameObject.WorldTransform.ToWorld( rest.ToLocal( placed ) ) : placed );
	}

	/// <summary>The actor's world transform as a UE FTransform (identity when the build recorded none).</summary>
	internal float[] UePose => _pose ??= ActorMatrix.Count == 12
		? KismetLib.TransformOf( new UMatrix
		{
			M00 = ActorMatrix[0], M01 = ActorMatrix[1], M02 = ActorMatrix[2], M10 = ActorMatrix[3], M11 = ActorMatrix[4], M12 = ActorMatrix[5],
			M20 = ActorMatrix[6], M21 = ActorMatrix[7], M22 = ActorMatrix[8], TX = ActorMatrix[9], TY = ActorMatrix[10], TZ = ActorMatrix[11],
		} )
		: KismetLib.IdentityTransform();
	float[] _pose;

	int IndexOf( string component ) => component is null ? -1 : TargetVars.FindIndex( v => string.Equals( v, component, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>The component variable whose bound object is <paramref name="go"/> or its nearest bound ancestor, or null.</summary>
	internal string VarOf( GameObject go )
	{
		for ( var x = go; x.IsValid(); x = x.Parent )
		{
			var i = TargetObjects.IndexOf( x );
			if ( i >= 0 && i < TargetVars.Count ) return TargetVars[i];
			if ( x == GameObject ) break;
		}
		return null;
	}

	/// <summary>Whether a traced object is part of this actor: under its own object or under one of its bound objects.</summary>
	internal bool Owns( GameObject go ) => go.IsValid() && (Under( go, GameObject ) || TargetObjects.Any( t => t.IsValid() && Under( go, t ) ));

	/// <summary>Stands for a line break inside a synced effect value (the blob is one effect per line).</summary>
	internal const char LineBreak = '\u001f';

	/// <summary>Host only: the running instance (null on clients, or when the class failed to load).</summary>
	internal BpInstance Instance;

	// shortcut: one synced "key=value" line blob (the plan's fallback; NetDictionary is untested in the trusted DLL), resent whole on change; switch to NetDictionary once verified live
#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Effects { get; set; } = "";
#pragma warning restore CS0618

	readonly SortedDictionary<string, string> _fx = new( StringComparer.Ordinal ); // host: effects written by shims
	bool _dirty;
	string _appliedBlob = "";
	readonly Dictionary<string, string> _applied = new( StringComparer.Ordinal );
	readonly Dictionary<GameObject, float> _baseIntensity = new();
	/// <summary>No sounds for a freshly built actor (its BeginPlay runs at map load). Reset in OnStart, before any update runs the VM.</summary>
	TimeSince _born = 0;

	string Tooltip => _applied.GetValueOrDefault( "@tooltip" ) ?? "";
	bool _partTips;

	/// <summary>Where the press ray lands on this actor (the client's look hit, which the host re-traces), or zero.</summary>
	Vector3 LookPoint( Ray? ray )
	{
		if ( ray is not { } r ) return Vector3.Zero;
		var tr = Scene.Trace.Ray( r, 200 ).WithoutTags( "trigger", "player" ).Run();
		return tr.Hit && Owns( tr.GameObject ) ? tr.HitPosition : Vector3.Zero;
	}

	/// <summary>The tooltip for a look: the looked-at component's (<c>@tooltip.&lt;var&gt;</c>, a class whose lookAt reads the hit) or the actor's.</summary>
	string TooltipAt( Ray? ray )
	{
		if ( !_partTips || ray is not { } r ) return Tooltip;
		var tr = Scene.Trace.Ray( r, 200 ).WithoutTags( "trigger", "player" ).Run();
		return tr.Hit && VarOf( tr.GameObject ) is { } v && _applied.TryGetValue( "@tooltip." + v, out var t ) ? t : Tooltip;
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => TooltipAt( e.Ray ) is { Length: > 0 } t ? new( t, "touch_app", "" ) : null;

	public bool CanPress( Component.IPressable.Event e ) => TooltipAt( e.Ray ).Length > 0;

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } || TooltipAt( e.Ray ).Length == 0 ) return false;
		RequestUse( 0, LookPoint( e.Ray ) ); // the selected action option; E always uses the first, as VotV's single-option use does
		return true;
	}

	protected override void OnStart()
	{
		_born = 0;
		// placed transforms of what an actor move (@pos/@rot) carries: this object and bound objects outside it
		// shortcut: taken at start, before any effect applies; a late joiner whose networked object already arrived moved would be moved twice, so check that in the first live run that moves an actor
		foreach ( var go in TargetObjects.Where( o => o.IsValid() && !Under( o, GameObject ) ).Append( GameObject ) ) _rest.TryAdd( go, go.WorldTransform );
	}

	static bool Under( GameObject a, GameObject b ) { for ( var x = a; x is not null; x = x.Parent ) if ( x == b ) return true; return false; }

	/// <summary>Host: drops this actor's instance and its pending latents; the last one gone resets the runtime for the next map load.</summary>
	protected override void OnDestroy() => VotvKismet.Forget( this );

	protected override void OnUpdate()
	{
		VotvKismet.Tick( Scene );
		LocalLook();
		if ( VotvKismet.IsHost && Instance is { Destroyed: false } ) Sense();
		foreach ( var (go, rate) in _spins ) // <var>.spin: a per-frame relative rotation, in the parent's space as AddRelativeRotation applies it
			if ( go.IsValid() ) go.LocalRotation = VotvKismet.SboxRotation( new[] { rate.x * Time.Delta, rate.y * Time.Delta, rate.z * Time.Delta } ) * go.LocalRotation;
		if ( _dirty && VotvKismet.IsHost )
		{
			_dirty = false;
			Effects = string.Join( "\n", _fx.Select( kv => kv.Key + "=" + kv.Value ) );
		}
		if ( Effects != _appliedBlob ) Apply( Effects ?? "" );
	}

	protected override void OnDisabled()
	{
		foreach ( var h in _loops.Values ) h?.Stop();
		_loops.Clear();
	}

	// ---------------------------------------------------------------- the local player's look and keys (every peer)

	static PlayerController _local;
	static float _localAt = -1;
	bool _hovered;

	/// <summary>s&amp;box key names and the FKey each sends (the number row, the numpad, and its +, -, Enter).</summary>
	static readonly (string Sbox, string Ue)[] KeyMap =
	{
		("0", "Zero"), ("1", "One"), ("2", "Two"), ("3", "Three"), ("4", "Four"), ("5", "Five"), ("6", "Six"), ("7", "Seven"), ("8", "Eight"), ("9", "Nine"),
		("kp_0", "NumPadZero"), ("kp_1", "NumPadOne"), ("kp_2", "NumPadTwo"), ("kp_3", "NumPadThree"), ("kp_4", "NumPadFour"),
		("kp_5", "NumPadFive"), ("kp_6", "NumPadSix"), ("kp_7", "NumPadSeven"), ("kp_8", "NumPadEight"), ("kp_9", "NumPadNine"),
		("kp_plus", "Add"), ("kp_minus", "Subtract"), ("kp_enter", "Enter"),
	};

	/// <summary>
	/// The local player starts or stops looking at this actor (mainPlayer_C's lookAt and playerLookAway, on the host), and
	/// while the host says it listens (<c>@keys</c>, a focused keypad) its typed keys go to the host as FKeys.
	/// </summary>
	// shortcut: the look follows PlayerController.Hovered, so it starts and ends where the use prompt does, not at VotV's look-trace range
	void LocalLook()
	{
		if ( _localAt != Time.Now ) (_localAt, _local) = (Time.Now, Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy ));
		var hovered = _local.IsValid() && ReferenceEquals( _local.Hovered, this );
		if ( hovered != _hovered )
		{
			_hovered = hovered;
			RequestInput( hovered ? 3 : 2, "", false, hovered ? LookPoint( _local.EyeTransform.ForwardRay ) : Vector3.Zero );
		}
		if ( !hovered || _applied.GetValueOrDefault( "@keys" ) != "1" || Mouse.Visibility == MouseVisibility.Visible ) return;
		var alt = Input.Keyboard.Down( "ALT" );
		foreach ( var (key, ue) in KeyMap )
			if ( Input.Keyboard.Pressed( key ) ) RequestInput( 1, ue, alt, Vector3.Zero );
			else if ( Input.Keyboard.Released( key ) ) RequestInput( 0, ue, alt, Vector3.Zero );
	}

	// ---------------------------------------------------------------- overlaps (host)

	readonly Dictionary<string, HashSet<KObject>> _overlaps = new( StringComparer.OrdinalIgnoreCase );
	TimeUntil _nextSense;

	/// <summary>
	/// Host, ~10 Hz: for every shape component the class binds overlap events to, the players and props inside its box
	/// (players by their chest point, grown by half a body as VotvDoor does) become begin/end overlaps on the VM. A sensor
	/// whose collision the bytecode turned off (<c>.col=0</c>) ends its overlaps, as UE does. The first pass after start
	/// reports actors already inside, as UE does when a component registers.
	/// </summary>
	// shortcut: 10 Hz, players and hand-port props only (not other translated actors), box test for every shape kind; run at physics rate with real shapes if a fast trigger needs it
	void Sense()
	{
		if ( _nextSense > 0 ) return;
		_nextSense = 0.1f;
		var bound = Instance.Class.Chain().SelectMany( c => c.Bindings ).Where( b => KCensus.DispatchedDelegates.Contains( b.Delegate ) ).Select( b => b.Component ).Distinct( StringComparer.OrdinalIgnoreCase );
		foreach ( var v in bound.ToList() )
		{
			var i = IndexOf( v );
			if ( Target( v ) is not { } box || At( TargetExtent, i ) is var extent && extent == Vector3.Zero ) continue;
			var inside = new HashSet<KObject>();
			// SetCollisionResponseTo*: a sensor that ignores the Pawn channel misses players, one that ignores PhysicsBody misses props (255: never set)
			// shortcut: only responses set by bytecode filter (template responses are not read); the other actor's response to the sensor's object type is not checked
			var responses = KismetLib.Responses( Instance.Vars.GetValueOrDefault( v ) as KObject );
			bool Senses( int channel ) => responses is null || responses[channel] != 0;
			if ( _fx.GetValueOrDefault( v + ".col" ) != "0" )
			{
				var half = extent * UnrealSpace.Scale;
				bool In( Vector3 world, float grow )
				{
					var d = box.WorldTransform.PointToLocal( world );
					var g = grow / MathF.Max( MathF.Abs( box.WorldScale.x ), 1e-3f );
					return MathF.Abs( d.x ) <= half.x + g && MathF.Abs( d.y ) <= half.y + g && MathF.Abs( d.z ) <= half.z + g;
				}
				foreach ( var p in Scene.GetAllComponents<PlayerController>() )
					if ( Senses( 2 ) && p.IsValid() && In( p.WorldPosition + Vector3.Up * 32, 16 ) && VotvKismet.PlayerProxy( p ) is { } proxy ) inside.Add( proxy );
				var reach = (half * new Vector3( MathF.Abs( box.WorldScale.x ), MathF.Abs( box.WorldScale.y ), MathF.Abs( box.WorldScale.z ) )).Length + 16;
				foreach ( var go in Scene.FindInPhysics( new Sphere( box.WorldPosition, reach ) ) )
					if ( Senses( 5 ) && go.GetComponentInParent<VotvPropMeta>() is { } meta && In( meta.WorldPosition, 0 ) ) inside.Add( VotvKismet.PropProxy( meta ) );
			}
			if ( !_overlaps.TryGetValue( v, out var was ) ) _overlaps[v] = was = new HashSet<KObject>();
			foreach ( var o in inside.Except( was ).ToList() ) VotvKismet.Overlap( this, v, o, true );
			foreach ( var o in was.Except( inside ).ToList() ) VotvKismet.Overlap( this, v, o, false );
			_overlaps[v] = inside;
		}
	}

	// ---------------------------------------------------------------- effects (host writes, every peer applies)

	/// <summary>Host: records an effect ("Cube.mesh", "PointLight.vis", "mesh.mat0", "@tooltip"); synced on the next update.</summary>
	internal void SetEffect( string key, string value )
	{
		value = (value ?? "").Replace( '\n', ' ' );
		if ( _fx.TryGetValue( key, out var old ) && old == value ) return;
		_fx[key] = value;
		_dirty = true;
	}

	internal IEnumerable<string> EffectKeys => _fx.Keys;

	/// <summary>Host: the current value of an effect, or null.</summary>
	internal string EffectValue( string key ) => _fx.GetValueOrDefault( key );

	void Apply( string blob )
	{
		_appliedBlob = blob;
		// <var>.snd last: a (re)start must hear the .sound/.vol/.pitch that came in the same blob (late joiners get them all at once)
		foreach ( var line in blob.Split( '\n', StringSplitOptions.RemoveEmptyEntries ).OrderBy( l => l.Contains( ".snd=" ) ? 1 : 0 ) )
		{
			var eq = line.IndexOf( '=' );
			if ( eq <= 0 ) continue;
			var (key, value) = (line[..eq], line[(eq + 1)..]);
			if ( _applied.TryGetValue( key, out var old ) && old == value ) continue;
			_applied[key] = value;
			if ( key.StartsWith( "@tooltip.", StringComparison.Ordinal ) ) _partTips = true;
			try { ApplyOne( key, value ); }
			catch ( Exception ex ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"[kismet] {ActorName}: effect {key}={value} failed: {ex.Message}" ); }
		}
	}

	/// <summary>The bound object of an SCS component variable, or null when it has none.</summary>
	internal GameObject Target( string component ) => IndexOf( component ) is var i and >= 0 && i < TargetObjects.Count && TargetObjects[i].IsValid() ? TargetObjects[i] : null;

	readonly Dictionary<string, SoundHandle> _loops = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<GameObject, Vector3> _basePos = new();
	int _serial;

	/// <summary>Host: a fresh value for <c>&lt;var&gt;.snd</c>, so every (re)start reaches the peers as a change.</summary>
	internal string NextSerial() => (++_serial).ToString( CultureInfo.InvariantCulture );

	void ApplyOne( string key, string value )
	{
		if ( key is "@tooltip" or "@keys" || key.StartsWith( "@tooltip.", StringComparison.Ordinal ) ) return;
		if ( key is "@pos" or "@rot" ) { MoveActor(); return; }
		if ( key == "@destroyed" ) // K2_DestroyActor: hidden and inert on every peer, late joiners included
		{
			if ( value != "1" ) return;
			foreach ( var go in TargetObjects ) Show( go, false );
			Show( GameObject, false );
			foreach ( var col in GameObject.GetComponentsInChildren<Collider>( true ) ) col.Enabled = false;
			foreach ( var h in _loops.Values ) h?.Stop();
			_loops.Clear();
			_spins.Clear();
			return;
		}
		var mount = Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;
		if ( key == "@hidden" ) // shortcut: un-hiding shows every target, even one a SetVisibility(false) hid; track both once a target needs it
		{
			foreach ( var go in TargetObjects ) Show( go, value != "1" );
			return;
		}
		var dot = key.LastIndexOf( '.' );
		if ( dot <= 0 || Target( key[..dot] ) is not { } target ) return; // merged, hidden or never built: counted by votv_kismet status
		var (component, what) = (key[..dot], key[(dot + 1)..]);
		var renderer = target.GetComponentInChildren<ModelRenderer>( true );
		var light = target.GetComponentInChildren<Light>( true );
		float Num() => float.TryParse( value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;
		switch ( what )
		{
			case "vis": Show( target, value == "1" ); break;
			case "mesh":
				if ( renderer is null ) break;
				renderer.Model = value.Length > 0 && mount?.MountUrl( value, ".vmdl" ) is { } url ? Model.Load( url ) : null;
				break;
			case "int":
				// shortcut: scales the built light by value / authored; lights without an authored value are left alone
				if ( light is null || IndexOf( component ) is not (var i and >= 0) || i >= TargetIntensity.Count || TargetIntensity[i] is not (var authored and > 0) ) break;
				if ( !_baseIntensity.TryGetValue( target, out var baseline ) ) _baseIntensity[target] = baseline = light.Intensity;
				light.Intensity = baseline * Num() / authored;
				break;
			case "rad":
				if ( light is PointLight point ) point.Radius = Num() * UnrealSpace.Scale;
				else if ( light is SpotLight spot ) spot.Radius = Num() * UnrealSpace.Scale;
				break;
			case "pos":
				{
					// K2_SetRelativeLocation: the move from the placed RelativeLocation, in the parent's space (the target's parent
					// stands for the Unreal attach parent where the build made pivots: doors and other actors on their own object)
					// shortcut: every peer gets each frame's position through the blob while a timeline runs; sync the timeline start and evaluate the curve on clients if many move at once
					var p = value.Split( ',' );
					if ( p.Length != 3 || IndexOf( component ) is not (var at and >= 0) ) break;
					float F( string x ) => float.TryParse( x, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 0;
					var rel = new Vector3( F( p[0] ), F( p[1] ), F( p[2] ) ) - At( TargetRelative, at );
					if ( !_basePos.TryGetValue( target, out var rest ) ) _basePos[target] = rest = at < TargetRestPos.Count ? TargetRestPos[at] : target.LocalPosition;
					target.LocalPosition = rest + new Vector3( rel.x, -rel.y, rel.z ) * UnrealSpace.Scale;
					break;
				}
			case "rot":
				{
					// K2_SetRelativeRotation: the turn from the placed RelativeRotation, applied on the target's own rest rotation
					if ( Floats( value ) is not { Length: 3 } r || IndexOf( component ) is not (var ri and >= 0) ) break;
					var placed = At( TargetRotation, ri );
					if ( !_baseRot.TryGetValue( target, out var rest ) ) _baseRot[target] = rest = ri < TargetRestRot.Count ? TargetRestRot[ri] : target.LocalRotation;
					target.LocalRotation = rest * VotvKismet.SboxRotation( new[] { placed.x, placed.y, placed.z } ).Inverse * VotvKismet.SboxRotation( r );
					break;
				}
			case "spin":
				_baseRot.TryAdd( target, target.LocalRotation );
				if ( Floats( value ) is { Length: 3 } w && w.Any( x => x != 0 ) ) _spins[target] = new Vector3( w[0], w[1], w[2] );
				else _spins.Remove( target );
				break;
			case "col":
				// ECollisionEnabled: 0 none; 1 query only, 2 physics only, 3 both all keep the s&box collider on
				// shortcut: query-only and physics-only both stay solid here; clients see the change a sync late, so one can briefly walk through a closing door
				foreach ( var col in target.GetComponentsInChildren<Collider>( true ) ) col.Enabled = value != "0";
				break;
			case "snd":
				PlaySound( component, target, value );
				break;
			case "sound": break; // read by the next .snd (UE restarts a playing component; the host sends that as a new .snd)
			case "vol" or "pitch":
				// the playing loop follows at once, as UAudioComponent's multipliers update its active sound
				if ( _loops.GetValueOrDefault( component ) is { } loop && Sound( component ) is var (_, vol, pitch) ) (loop.Volume, loop.Pitch) = (vol, pitch);
				break;
			case "text" or "halign":
				if ( target.GetComponentInChildren<VotvTextSign>( true ) is { } sign )
					sign.Set( (_applied.GetValueOrDefault( component + ".text" ) ?? sign.Text ?? "").Replace( LineBreak, '\n' ),
						_applied.GetValueOrDefault( component + ".halign" ) switch { "0" => TextRenderer.HAlignment.Left, "1" => TextRenderer.HAlignment.Center, "2" => TextRenderer.HAlignment.Right, _ => sign.HorizontalAlignment } );
				break;
			case "fx":
				{
					// Cascade through VotvParticle on every peer; "" deactivates
					var fx = target.Components.Get<VotvParticle>( FindMode.EverythingInSelf );
					if ( value.Length == 0 ) { if ( fx.IsValid() ) fx.Enabled = false; break; }
					if ( !fx.IsValid() )
					{
						fx = target.AddComponent<VotvParticle>( false );
						fx.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
					}
					fx.AutoDestroy = false;
					if ( fx.AssetPath == value && fx.Enabled ) break;
					fx.Enabled = false;
					fx.AssetPath = value;
					fx.Enabled = true;
					break;
				}
			case "obj":
				{
					// SetCollisionObjectType: a player blocks against WorldStatic..Destructible and VotV's "sound" channel; VotV's other
					// custom object types (trigger, fire, water, ...) default to Overlap or Ignore for a pawn, so the collider stops blocking
					// shortcut: the channel defaults come from VotV's DefaultEngine.ini and the player capsule is assumed to keep them; props are treated like players
					var ch = int.TryParse( value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c ) ? c : 0;
					var solid = ch is (>= 0 and <= 7) and not (3 or 4) or 14;
					foreach ( var col in target.GetComponentsInChildren<Collider>( true ) ) col.IsTrigger = !solid;
					break;
				}
			case "scale":
				{
					// SetRelativeScale3D: the ratio to the scale before bytecode changed it, on the built object's rest scale
					// shortcut: mirroring (a negative ratio) is applied as its absolute value, as the map build applies text scales
					if ( Floats( value ) is not { Length: 3 } k ) break;
					if ( !_baseScale.TryGetValue( target, out var rest ) ) _baseScale[target] = rest = target.LocalScale;
					target.LocalScale = rest * new Vector3( MathF.Abs( k[0] ), MathF.Abs( k[1] ), MathF.Abs( k[2] ) );
					break;
				}
			case "dmat":
				// DecalComponent.SetDecalMaterial: the parent material of the decal's (dynamic) material
				// shortcut: the decal keeps the texture it was built with; grime_C sets the material it was placed with, so only a swap to another grime type (a loaded save) would differ; port BuildDecals' texture lookup when that matters
				break;
			case "p_alpha" or "p_opacity" when target.GetComponent<VotvDecal>() is { } decal:
				{
					// a decal's dynamic material: WorldReader reads a placed decal's opacity as its MID's "opacity" times "alpha", which grime_C's clean() lowers
					float P( string name ) => _applied.GetValueOrDefault( component + ".p_" + name ) is { } v && float.TryParse( v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 1f;
					decal.Opacity = Math.Clamp( P( "opacity" ) * P( "alpha" ), 0, 1 );
					if ( target.GetComponent<Decal>( true ) is { } drawn ) drawn.ColorTint = decal.Tint.WithAlpha( decal.Opacity );
					break;
				}
			default:
				// MaterialInstanceDynamic.SetVectorParameterValue: a Vector4 shader attribute (see the scalar shortcut below)
				if ( what.StartsWith( "c_", StringComparison.Ordinal ) && renderer is not null && Floats( value ) is { Length: 4 } rgba )
				{
					renderer.Attributes.Set( what[2..], new Vector4( rgba[0], rgba[1], rgba[2], rgba[3] ) );
					break;
				}
				// SetScalarParameterValueOnMaterials: set on the renderer as a shader attribute
				// shortcut: the mount's converted VotV materials read none of these parameters yet, so nothing changes on screen (keypad digits, sink grime); expose them in the material converter
				if ( what.StartsWith( "p_", StringComparison.Ordinal ) && renderer is not null )
				{
					renderer.Attributes.Set( what[2..], Num() );
					break;
				}
				if ( what.StartsWith( "mat" ) && int.TryParse( what[3..], out var slot ) && renderer is not null && slot >= 0 && slot < renderer.Materials.Count )
					renderer.Materials.SetOverride( slot, value.Length > 0 && mount?.MountUrl( value, ".vmat" ) is { } m && Material.Load( m ) is { IsError: false } mat ? mat : null );
				break;
		}
	}

	readonly Dictionary<GameObject, Transform> _rest = new();
	readonly Dictionary<GameObject, Vector3> _baseScale = new();
	readonly Dictionary<GameObject, Rotation> _baseRot = new();
	readonly Dictionary<GameObject, Vector3> _spins = new();

	static float[] Floats( string s )
	{
		var p = s.Split( ',' );
		var f = new float[p.Length];
		for ( var i = 0; i < p.Length; i++ ) if ( !float.TryParse( p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out f[i] ) ) return null;
		return f;
	}

	/// <summary>
	/// <c>@pos</c>/<c>@rot</c> (K2_SetActorTransform): moves this object and the bound objects outside it by the change from
	/// the placed actor transform, so every part keeps its place relative to the actor.
	/// </summary>
	void MoveActor()
	{
		var placed = UePose;
		var pos = _applied.GetValueOrDefault( "@pos" ) is { } ps && Floats( ps ) is { Length: 3 } p ? p : placed[4..7];
		var q = _applied.GetValueOrDefault( "@rot" ) is { } rs && Floats( rs ) is { Length: 3 } r ? KismetLib.Quat( r ) : placed[..4];
		var (t0, t1) = (VotvKismet.SboxTransform( placed ), VotvKismet.SboxTransform( new[] { q[0], q[1], q[2], q[3], pos[0], pos[1], pos[2], placed[7], placed[8], placed[9] } ));
		foreach ( var (go, rest) in _rest ) if ( go.IsValid() ) go.WorldTransform = t1.ToWorld( t0.ToLocal( rest ) );
	}

	/// <summary>
	/// <c>&lt;var&gt;.snd</c>: "0" stops the audio component; any other value (a play serial) restarts its template sound at the
	/// target. A looping sound keeps playing until stopped, so a late joiner (or the first second after build) starts the
	/// loops it finds on and skips one-shots that already played.
	/// </summary>
	// shortcut: the component's AttenuationSettings override is ignored (the sound's own applies); a one-shot's component stays "active" after it ends, which only matters to Activate(false)
	/// <summary>
	/// An audio component's sound as it would play now: the template's "path|volume|pitch", with SetSound's <c>.sound</c>
	/// and the <c>.vol</c>/<c>.pitch</c> multipliers applied; null when it has none.
	/// </summary>
	(string Path, float Volume, float Pitch)? Sound( string component )
	{
		var p = (At( TargetSound, IndexOf( component ) ) ?? "").Split( '|' );
		static float F( string[] a, int i ) => a.Length > i && float.TryParse( a[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 1f;
		float Mul( string what ) => _applied.GetValueOrDefault( component + "." + what ) is { } m && float.TryParse( m, NumberStyles.Float, CultureInfo.InvariantCulture, out var f ) ? f : 1f;
		var path = _applied.GetValueOrDefault( component + ".sound" ) is { } set ? set : p[0];
		return string.IsNullOrEmpty( path ) ? null : (path, F( p, 1 ) * Mul( "vol" ), F( p, 2 ) * Mul( "pitch" ));
	}

	void PlaySound( string component, GameObject target, string value )
	{
		if ( _loops.Remove( component, out var old ) ) old?.Stop();
		if ( value == "0" || Sound( component ) is not var (path, volume, pitch) ) return;
		var loops = (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.AudioLoops( path ) == true;
		if ( loops ) _loops[component] = VotvAudio.Loop( path, target.WorldPosition, volume, pitch: pitch );
		else if ( _born > 1f ) VotvAudio.Play( path, target.WorldPosition, volume, pitch );
	}

	/// <summary>Shows or hides a target. The actor's own object only toggles its renderers, so this component keeps updating.</summary>
	void Show( GameObject go, bool on )
	{
		if ( !go.IsValid() ) return;
		if ( go != GameObject ) { go.Enabled = on; return; }
		foreach ( var r in go.GetComponentsInChildren<ModelRenderer>( true ) ) r.Enabled = on;
	}

	// ---------------------------------------------------------------- RPCs

	/// <summary>
	/// Use request from a client: the host runs the Blueprint's actionOptionIndex for that action option, with the hit the
	/// host re-traces toward <paramref name="point"/> (where the client's look landed; zero when it missed).
	/// </summary>
	[Rpc.Host]
	public void RequestUse( int option, Vector3 point )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvBlueprintActor>()?.GetMethod( nameof( RequestUse ) );
		if ( method == null ) { HostUse( option, point ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUse ), TypeName = typeof( VotvBlueprintActor ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostUse( option, point )
		};
		__rpc_Wrapper( in wrapped, option, point );
#else
		HostUse( option, point );
#endif
	}

	void HostUse( int option, Vector3 point )
	{
		// Only this fixed entry is reachable from the wire, never a function name.
		// The host's own lookAt result for the re-traced component (or the actor), not the client's view: empty means VotV would not let anyone use it now.
		if ( !VotvKismet.IsHost || option is < 0 or > 15 || !float.IsFinite( point.x + point.y + point.z ) || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 200 )
			|| VotvRpcGuard.Caller( Scene ) is not { } caller ) return;
		var hit = VotvKismet.HitFor( this, caller, point );
		var part = (hit.GetValueOrDefault( "Component" ) as KComponent)?.Var;
		var tip = part is not null && _fx.TryGetValue( "@tooltip." + part, out var t ) ? t : _fx.GetValueOrDefault( "@tooltip" );
		if ( tip is not { Length: > 0 } ) return;
		VotvKismet.Use( this, option, caller, hit );
	}

	/// <summary>
	/// Look and key input from a client (<see cref="LocalLook"/>): kind 3 look starts (at <paramref name="point"/>), 2 look
	/// ends, 1/0 an FKey pressed/released with Alt held or not. The host checks the range, the kind and the key list.
	/// </summary>
	[Rpc.Host]
	public void RequestInput( int kind, string key, bool alt, Vector3 point )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvBlueprintActor>()?.GetMethod( nameof( RequestInput ) );
		if ( method == null ) { HostInput( kind, key, alt, point ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestInput ), TypeName = typeof( VotvBlueprintActor ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostInput( kind, key, alt, point )
		};
		__rpc_Wrapper( in wrapped, kind, key, alt, point );
#else
		HostInput( kind, key, alt, point );
#endif
	}

	void HostInput( int kind, string key, bool alt, Vector3 point )
	{
		// a look-away is always accepted (it only unfocuses); everything else needs the caller next to the actor
		if ( !VotvKismet.IsHost || kind is < 0 or > 3 || key is not { Length: <= 16 } || !float.IsFinite( point.x + point.y + point.z )
			|| (kind != 2 && !VotvRpcGuard.CallerNear( Scene, WorldPosition, 200 )) || VotvRpcGuard.Caller( Scene ) is not { } caller ) return;
		VotvKismet.Input( this, kind, key, alt, point, caller );
	}

	/// <summary>
	/// Host: a one-shot for every peer (kind 0 = PlaySound2D, 1 = PlaySoundAtLocation, 2 = a hint text for the player nearest
	/// <paramref name="position"/>, 3 = a Cascade emitter at <paramref name="position"/> scaled by <paramref name="volume"/>, 4 =
	/// the player whose object id is <paramref name="path"/> moves to <paramref name="position"/> facing yaw <paramref name="volume"/>).
	/// </summary>
	internal void SendFx( int kind, string path, Vector3 position, float volume, float pitch )
	{
		if ( _born > 1f && !string.IsNullOrEmpty( path ) ) Fx( kind, path, position, volume, pitch );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public void Fx( int kind, string path, Vector3 position, float volume, float pitch )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvBlueprintActor>()?.GetMethod( nameof( Fx ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( Fx ), TypeName = typeof( VotvBlueprintActor ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly ) }, Resume = () => PlayFx( kind, path, position, volume, pitch )
			};
			__rpc_Wrapper( in wrapped, kind, path, position, volume, pitch );
			return;
		}
#endif
		PlayFx( kind, path, position, volume, pitch );
	}

	void PlayFx( int kind, string path, Vector3 position, float volume, float pitch )
	{
		if ( Rpc.Caller is { IsHost: false } || path is not { Length: > 0 and <= 200 } ) return;
		if ( kind == 2 ) // lib_C.addHint: shown to the player the host picked (the one nearest the sent position)
		{
			var players = Scene.GetAllComponents<PlayerController>().Where( p => p.IsValid() ).ToList();
			if ( players.MinBy( p => p.WorldPosition.DistanceSquared( position ) ) is { IsProxy: false } ) VotvShared.ShowToast( path );
			return;
		}
		if ( !float.IsFinite( volume ) || !float.IsFinite( pitch ) || !float.IsFinite( position.x + position.y + position.z ) ) return;
		if ( kind == 4 ) // K2_SetActorTransform on a player: only its owner can move it
		{
			if ( !Guid.TryParse( path, out var id ) || Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy && p.GameObject.Id == id ) is not { } me ) return;
			me.WorldPosition = position;
			me.Transform.ClearInterpolation();
			me.EyeAngles = me.EyeAngles.WithYaw( volume );
			if ( me.Body.IsValid() ) me.Body.Velocity = Vector3.Zero;
			return;
		}
		if ( !path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return;
		if ( kind == 3 ) { VotvParticle.Spawn( Scene, path, position, Rotation.Identity, Math.Clamp( volume, .01f, 10f ) ); return; }
		(volume, pitch) = (Math.Clamp( volume, 0f, 2f ), Math.Clamp( pitch, .25f, 3f ));
		if ( kind != 0 ) { VotvAudio.Play( path, position, volume, pitch ); return; }
		// shortcut: VotV's 2D sounds are the local player's; here peers near the actor hear them 2D, far ones not at all
		var local = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy );
		if ( local is null || local.WorldPosition.Distance( WorldPosition ) > 400 ) return;
		if ( VotvAudio.Play( path, position, volume, pitch ) is { } h ) (h.SpacialBlend, h.DistanceAttenuation, h.OcclusionEnabled) = (0, false, false);
	}

	// ---------------------------------------------------------------- console (host only)

	static void Info( string s ) => Sandbox.Internal.GlobalGameNamespace.Log.Info( s );

	/// <summary>
	/// <c>votv_kismet [status | on | off | class...]</c>: shows the runtime, or sets the host's opt-in set: <c>on</c> is the
	/// default set (<see cref="KCensus.DefaultClasses"/>), <c>off</c> runs every hand port (to compare), a list names classes (subclasses follow). The host
	/// decides; clients take its set. It applies when the map scene is next built: s&amp;box keeps a built mount scene and
	/// reuses it on a map reload, so in practice after an s&amp;box restart.
	/// </summary>
	[ConCmd( "votv_kismet" )]
	public static void KismetCommand( string a = "status", string b = "", string c = "", string d = "", string e = "", string f = "" )
	{
		var args = new[] { a, b, c, d, e, f }.Where( s => !string.IsNullOrWhiteSpace( s ) ).Select( s => s.Trim() ).ToList();
		if ( args.Count > 0 && !args[0].Equals( "status", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( !VotvKismet.IsHost ) { Info( "votv_kismet: the host decides the set." ); return; }
			VotvKismet.Classes.Clear();
			if ( args[0].Equals( "on", StringComparison.OrdinalIgnoreCase ) ) VotvKismet.Classes.UnionWith( KCensus.DefaultClasses );
			else if ( !args[0].Equals( "off", StringComparison.OrdinalIgnoreCase ) ) VotvKismet.Classes.UnionWith( args );
			VotvKismet.Publish( now: true );
			// shortcut: SceneLoader has no public way to drop its built scene, so a same-session reload keeps the old set; build both paths and pick at start if A/B in one session is needed
			Info( $"votv_kismet: opt-in set [{string.Join( ", ", VotvKismet.Classes )}]; applies when the map is next built (restart s&box; a map reload reuses the built scene)." );
			return;
		}
		Info( VotvKismet.Status() );
	}

	/// <summary><c>votv_kismet_trace [on|off]</c>: logs every Blueprint and native call the host VM makes.</summary>
	[ConCmd( "votv_kismet_trace" )]
	public static void TraceCommand( string mode = "on" )
	{
		VotvKismet.Tracing = !mode.Trim().Equals( "off", StringComparison.OrdinalIgnoreCase );
		if ( VotvKismet.Vm is { } vm ) vm.Trace = VotvKismet.Tracing ? s => Info( "[kismet] " + s ) : null;
		Info( $"votv_kismet_trace: {(VotvKismet.Tracing ? "on" : "off")}" );
	}

	/// <summary><c>votv_kismet_fire &lt;actor|class|all&gt; &lt;event&gt;</c>: host calls a Blueprint event, e.g. <c>trigger_lightRoot_C flick</c>.</summary>
	[ConCmd( "votv_kismet_fire" )]
	public static void FireCommand( string who = "", string function = "" )
	{
		if ( !VotvDayNight.CanAdmin ) { Info( "votv_kismet_fire: host only." ); return; }
		if ( string.IsNullOrWhiteSpace( function ) ) { Info( "usage: votv_kismet_fire <actor|class|all> <event>" ); return; }
		Info( $"votv_kismet_fire: {function} on {VotvKismet.Fire( who.Trim(), function.Trim() )} actor(s)." );
	}

	/// <summary><c>votv_kismet_use &lt;actor&gt;</c>: host presses a translated actor as the local player (parity runs).</summary>
	[ConCmd( "votv_kismet_use" )]
	public static void UseCommand( string who = "" )
	{
		if ( !VotvDayNight.CanAdmin ) { Info( "votv_kismet_use: host only." ); return; }
		var actor = VotvKismet.Actors.FirstOrDefault( x => string.Equals( x.ActorName, who.Trim(), StringComparison.OrdinalIgnoreCase ) );
		if ( actor is null ) { Info( $"votv_kismet_use: no translated actor '{who}'." ); return; }
		VotvKismet.Use( actor, 0, actor.Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy ) );
		Info( $"votv_kismet_use: used {actor.ActorName}." );
	}

	/// <summary><c>votv_kismet_census &lt;pak path&gt;</c>: reachable calls of a class the VM cannot answer yet (empty = clean).</summary>
	[ConCmd( "votv_kismet_census" )]
	public static void CensusCommand( string path = "VotV/Content/objects/lightswitch" )
	{
		try
		{
			var vm = VotvKismet.Vm ?? VotvKismet.NewVm();
			if ( vm is null ) { Info( "votv_kismet_census: VotV is not mounted." ); return; }
			var census = KCensus.Run( vm, vm.Load( path.Trim() ), Array.Empty<string>() );
			Info( $"votv_kismet_census {census.Class.Name}: {(census.Clean ? "CLEAN" : "missing " + string.Join( ", ", census.Missing ))}"
				+ (census.Unsupported.Count > 0 ? $"; opcodes {string.Join( ", ", census.Unsupported.Keys )}" : "") );
		}
		catch ( Exception ex ) { Info( $"votv_kismet_census: {ex.Message}" ); }
	}
}
