using System;
using System.Collections.Generic;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
// The standalone DLL build doesn't run s&box's source generator, so tick subscription is declared by hand.
public sealed partial class VotvAriral : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's cloaked follower <c>npc_arirFollower</c> (docs/brains-and-power.md §3.4): an invisible Ariral that stalks a
/// player, freezes while watched, grabs loose props and throws them with target lead, eats food, opens doors and slaps.
/// The brain runs on the host (the owner); every machine draws the shimmering cloak and plays its footsteps from the
/// synced transform. It has a radar blip (tagged votv-npc) and cannot be damaged. Reputation (§3.1) lives on
/// <see cref="VotvEventDirector.ArirReputation"/>; the helpers here hold VotV's maths.
/// </summary>
[Title( "VotV Ariral" ), Category( "Voices of the Void" ), Icon( "visibility_off" )]
public sealed partial class VotvAriral : Component
{
	/// <summary>Prank is VotV's follower; the rest narrow it for testing and for the prank pool's other entries.</summary>
	public enum Mode { Prank, Stalk, Throw, Slap, Steal, Lights, Door }

	public const string Tag = "votv-ariral";
	const float Cm = UnrealSpace.Scale, MaxLife = 120;
	const string SuitMesh = "VotV/Content/meshes/kerfurAnthro/sk/kerfurOmega_ariralSuitSkin";
	// impact_bodyH_slap_Cue's waves (0004..0006); 0001..0003 are the plain body impacts.
	internal static readonly string[] Slaps = { "/Game/audio/effects/physics/impact/impact_bodyH_0004", "/Game/audio/effects/physics/impact/impact_bodyH_0005", "/Game/audio/effects/physics/impact/impact_bodyH_0006" };
	internal static readonly string[] Thuds = { "/Game/audio/effects/physics/impact/impact_bodyH_0001", "/Game/audio/effects/physics/impact/impact_bodyH_0002", "/Game/audio/effects/physics/impact/impact_bodyH_0003" };
	// outsideAlien_Cue's waves.
	internal static readonly string[] Vocals = Enumerable.Range( 1, 8 ).Select( i => $"/Game/audio/effects/outsideAlien-0{i}" ).ToArray();
	internal const string EatSound = "/Game/audio/effects/eat", SwingSound = "/Game/audio/effects/swing", PooScream = "/Game/audio/effects/argemusScream";

	/// <summary>punch strength (cm/s) and damage by reputation tier 0..4.</summary>
	static readonly float[] PunchSpeed = { 1500, 1000, 500, 200, 100 }, PunchDamage = { 25, 10, 0, 0, 0 };
	public static readonly string[] TierNames = { "Worst (mean)", "Bad (inconvenient)", "Normal (neutral)", "Good", "Loyal (flirty)" };

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>Briefly more visible while it slaps, throws or bolts.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Revealed { get; set; }
#pragma warning restore CS0618

	public Mode Behaviour { get; set; }
	public PlayerController Target { get; set; }

	// host brain
	bool _slapped, _canMove = true, _fleeing;
	int _fed = 8, _side = 1;
	Vector3 _goal, _fleeGoal, _lastTargetPos, _targetVelocity, _carryFrom;
	float _targetSpeed;
	Rigidbody _carry;
	VotvDoor _doorGoal;
	VotvLightSwitch _switchGoal;
	TimeSince _life, _seen = 10, _stuck, _carried, _arrived;
	TimeUntil _loop, _grab, _mischief = 10, _rescan, _carryUntil, _revealEnd;
	List<Rigidbody> _props = new();
	readonly List<(Rigidbody Body, TimeSince Age)> _thrown = new();

	// every machine
	GameObject _visual;
	Material _cloak;
	float _opacity = -1, _stride;
	Vector3 _lastPos;

	// ---------------------------------------------------------------- reputation (§3.1)

	/// <summary>ariralRepEventHandler.calcRep: 0 ≤-75, 1 ≤-25, 3 ≥25, 4 ≥75, else 2.</summary>
	public static int Tier( float rep ) => rep <= -75 ? 0 : rep <= -25 ? 1 : rep >= 75 ? 4 : rep >= 25 ? 3 : 2;

	/// <summary>lib.addAriralRep: r / D with d = |rep/100|, clamped -100..100.</summary>
	public static float AddRep( float rep, float r )
	{
		var d = Math.Clamp( MathF.Abs( rep / 100 ), 0, 1 );
		var div = rep >= 0 ? (r < 0 ? MathX.Lerp( 1.5f, .75f, d ) : MathX.Lerp( 1, 4, d )) : (r < 0 ? MathX.Lerp( 1, 2, d ) : MathX.Lerp( 1, 5, d ));
		return Math.Clamp( rep + r / div, -100, 100 );
	}

	static float Rep( Scene scene ) => VotvEventDirector.Find( scene )?.ArirReputation ?? 0;

	static void HostAddRep( Scene scene, float r ) => VotvEventDirector.Find( scene )?.HostAddArirRep( r );

	// ---------------------------------------------------------------- props

	static string Describe( GameObject go )
	{
		var meta = go.GetComponentInParent<VotvPropMeta>() ?? go.GetComponentInChildren<VotvPropMeta>();
		return $"{go.Name} {go.Parent?.Name} {meta?.PropId} {meta?.ActorClass} {meta?.ActorName} {meta?.DisplayName}";
	}

	/// <summary>A food shrimp (prop_food_shrimp, shrimp packs), not the shrimp irradiator, hole shrimp or floaties.</summary>
	internal static bool IsShrimp( GameObject go )
	{
		var s = Describe( go );
		return s.Contains( "shrimp", StringComparison.OrdinalIgnoreCase ) && !s.Contains( "irradiator", StringComparison.OrdinalIgnoreCase )
			&& !s.Contains( "holeshrimp", StringComparison.OrdinalIgnoreCase ) && !s.Contains( "floaties", StringComparison.OrdinalIgnoreCase );
	}

	internal static bool IsPoo( GameObject go )
	{
		var s = Describe( go );
		return s.Contains( "prop_poo", StringComparison.OrdinalIgnoreCase ) || s.Contains( "grime_poo", StringComparison.OrdinalIgnoreCase )
			|| (go.GetComponentInParent<VotvPropMeta>()?.PropId?.Equals( "poo", StringComparison.OrdinalIgnoreCase ) ?? false);
	}

	internal static bool IsFood( GameObject go ) => go.GetComponentInParent<VotvPropMeta>()?.Kind == VotvItemKind.Food || IsShrimp( go );

	/// <summary>A loose prop it can lift: simulating, not heavy_, not a player, vehicle, NPC or another Ariral's.</summary>
	internal static bool Grabbable( Rigidbody b ) => b.IsValid() && b.Active && b.MotionEnabled && !b.IsProxy && b.PhysicsBody.IsValid() && b.Mass <= 60
		&& !b.GameObject.Tags.Has( VotvNpcSync.NpcTag ) && !b.GetComponentInParent<PlayerController>().IsValid() && !b.GetComponentInParent<VotvAtv>().IsValid()
		&& !(b.GetComponentInParent<VotvPropMeta>()?.ActorClass?.StartsWith( "heavy", StringComparison.OrdinalIgnoreCase ) ?? false)
		&& b.GameObject.GetBounds().Size.Length < 90;

	// ---------------------------------------------------------------- spawning

	/// <summary>Host: a cloaked Ariral somewhere behind <paramref name="target"/> (or at <paramref name="at"/>).</summary>
	public static VotvAriral HostSpawn( Scene scene, Mode mode, PlayerController target, Vector3? at = null )
	{
		if ( !scene.IsValid() || !target.IsValid() || (Networking.IsActive && !Networking.IsHost) ) return null;
		var go = new GameObject( false, "VotV Ariral (cloaked)" ) { NetworkMode = NetworkMode.Object };
		go.Tags.Add( VotvNpcSync.NpcTag );
		go.Tags.Add( Tag );
		go.WorldPosition = at ?? SpawnPoint( scene, target );
		go.WorldRotation = Rotation.FromYaw( Rotation.LookAt( (target.WorldPosition - go.WorldPosition).WithZ( 0 ) ).Yaw() );
		var ariral = go.AddComponent<VotvAriral>();
		ariral.Behaviour = mode;
		ariral.Target = target;
		go.Enabled = true;
		if ( Networking.IsActive ) go.NetworkSpawn();
		return ariral;
	}

	/// <summary>Grounded and out of sight behind the player, 12–25 m away; else just behind them.</summary>
	static Vector3 SpawnPoint( Scene scene, PlayerController target )
	{
		var behind = -target.EyeAngles.ToRotation().Forward.WithZ( 0 ).Normal;
		for ( var i = 0; i < 10; i++ )
		{
			var direction = Rotation.FromYaw( Game.Random.Float( -70, 70 ) ) * behind;
			var point = target.WorldPosition + direction * Game.Random.Float( 1200, 2500 ) * Cm;
			var ground = scene.Trace.Ray( point + Vector3.Up * 400, point + Vector3.Down * 800 ).WithoutTags( "player", VotvNpcSync.NpcTag ).Run();
			if ( !ground.Hit || ground.Normal.z < .55f ) continue;
			var wall = scene.Trace.Ray( target.EyePosition, ground.HitPosition + Vector3.Up * 60 ).IgnoreGameObjectHierarchy( target.GameObject ).WithoutTags( "player" ).Run();
			// Behind a wall is better than in the open: it should arrive unseen.
			if ( wall.Hit || i >= 6 ) return ground.HitPosition;
		}
		return target.WorldPosition + behind * 160;
	}

	// ---------------------------------------------------------------- look (every machine)

	static Model _suit;
	static bool _suitTried;

	/// <summary>VotV's kerfurOmega_ariralSuitSkin in its bind pose (the mount only serves static meshes as models).</summary>
	static Model SuitModel()
	{
		if ( _suitTried ) return _suit;
		_suitTried = true;
		try
		{
			if ( Sandbox.Mounting.Directory.Get( "votv" ) is VotvMount mount )
			{
				var pkg = mount.Open( SuitMesh );
				_suit = VotvModel.Build( mount, pkg, SkeletalMeshReader.Read( pkg ), "mount://votv/meshes/kerfurAnthro/sk/kerfurOmega_ariralSuitSkin.vmdl", SuitMesh, mirror: false, collision: false );
			}
		}
		catch ( Exception e ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV Ariral suit mesh: {e.Message}" ); }
		if ( _suit is { IsError: true } ) _suit = null;
		return _suit;
	}

	protected override void OnStart()
	{
		_lastPos = WorldPosition;
		_life = 0;
		_lastTargetPos = Target.IsValid() ? Target.WorldPosition : WorldPosition;
		_side = Game.Random.Int( 0, 1 ) * 2 - 1;
		_visual = new GameObject( GameObject, true, "Cloak" ) { NetworkMode = NetworkMode.Never };
		var renderer = _visual.AddComponent<ModelRenderer>();
		var model = SuitModel();
		if ( model is null )
		{
			// A man-sized silhouette when the suit mesh can't be read.
			model = Model.Load( "models/citizen/citizen.vmdl" );
			if ( model is null or { IsError: true } )
			{
				model = Model.Load( "models/dev/box.vmdl" );
				var size = Vector3.Max( model.Bounds.Size, Vector3.One );
				_visual.LocalScale = new Vector3( 18 / size.x, 18 / size.y, 78 / size.z );
				_visual.LocalPosition = Vector3.Up * 39;
			}
		}
		// The bind pose faces Unreal +Y (s&box -Y); turn it to face where it walks.
		else _visual.LocalRotation = Rotation.FromYaw( 90 );
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		// mat_arirCloak is a translucent refraction material: a faint glassy ripple.
		_cloak = Material.Load( "materials/default.vmat" )?.CreateCopy();
		if ( _cloak is not null )
		{
			_cloak.SetFeature( "F_TRANSLUCENT", 1 );
			_cloak.Set( "g_tColor", Texture.White );
			_cloak.Set( "g_vColorTint", new Vector4( .7f, .8f, .85f, 1 ) );
			_cloak.Set( "g_flRoughnessScaleFactor", .04f );
			_cloak.Set( "g_flMetalness", .5f );
			renderer.MaterialOverride = _cloak;
		}
		UpdateCloak( 0 );
	}

	protected override void OnUpdate()
	{
		var moved = (WorldPosition - _lastPos).WithZ( 0 ).Length;
		_lastPos = WorldPosition;
		var speed = Time.Delta > 0 ? moved / Time.Delta : 0;
		UpdateCloak( speed );
		// lib.step: surface footsteps, here on every machine from the synced movement (teleports skipped).
		if ( moved < 60 && (_stride += moved) > 42 )
		{
			_stride = 0;
			Step( speed );
		}
		if ( !IsProxy ) Brain();
	}

	void UpdateCloak( float speed )
	{
		if ( _cloak is null ) return;
		var target = Revealed ? .14f : speed > 250 ? .09f : .05f;
		var next = _opacity < 0 ? target : MathX.Lerp( _opacity, target, MathF.Min( 1, Time.Delta * 6 ) );
		if ( MathF.Abs( next - _opacity ) < .003f ) return;
		_opacity = next;
		_cloak.Set( "g_flOpacityScale", _opacity );
	}

	void Step( float speed )
	{
		var feet = WorldPosition;
		var hit = Scene.Trace.Ray( feet + Vector3.Up * 8, feet - Vector3.Up * 24 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run();
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		if ( !hit.Hit || !go.IsValid() ) return;
		var meta = go.GetComponentInParent<VotvPropMeta>();
		var sounds = VotvFootsteps.Pick( go.Name, go.Parent?.Name, meta?.PropId, meta?.ActorClass, hit.Surface?.ResourceName );
		VotvAudio.Play( sounds[Game.Random.Int( 0, sounds.Length - 1 )], feet, Math.Clamp( speed / 300, .45f, .9f ), Game.Random.Float( .93f, 1.07f ), 900 );
	}

	// ---------------------------------------------------------------- brain (host)

	List<PlayerController> Players() => Scene.GetAllComponents<PlayerController>().Where( p => p.IsValid() && p.Active ).ToList();

	Vector3 Chest => WorldPosition + Vector3.Up * 120 * Cm;

	void Brain()
	{
		if ( !Target.IsValid() || !Target.Active )
		{
			Target = Players().OrderBy( p => p.WorldPosition.Distance( WorldPosition ) ).FirstOrDefault();
			if ( !Target.IsValid() ) { GameObject.Destroy(); return; }
			_lastTargetPos = Target.WorldPosition;
		}
		if ( Revealed && _revealEnd <= 0 ) Revealed = false;
		if ( _life > MaxLife + 60 ) { GameObject.Destroy(); return; }
		if ( _life > MaxLife && !_fleeing ) RunAway();

		if ( _loop <= 0 )
		{
			_loop = .5f;
			Observe();
			OpenDoors();
			Contact();
			ChooseGoal();
		}
		if ( _mischief <= 0 )
		{
			_mischief = 10;
			Mischief();
		}
		if ( _carry.IsValid() ) Carry();
		else if ( !_slapped && _grab <= 0 && Behaviour is Mode.Prank or Mode.Throw or Mode.Steal )
		{
			_grab = Game.Random.Float( .01f, .05f );
			TryGrab();
		}
		TrackThrown();

		if ( _fleeing )
		{
			// Despawns 1 s after reaching its spot, or once nobody is near enough to notice.
			var far = Players().All( p => p.WorldPosition.Distance( WorldPosition ) > 3000 );
			if ( far || (WorldPosition - _fleeGoal).WithZ( 0 ).Length < 60 ) { if ( _arrived > 1 ) { GameObject.Destroy(); return; } }
			else _arrived = 0;
		}
		if ( _canMove && !_carry.IsValid() ) MoveTowards( _goal, Speed() );
		else if ( Target.IsValid() ) Face( Target.WorldPosition - WorldPosition );
	}

	/// <summary>
	/// The 0.5 s observation loop: canMove = (not rendered for 5 s OR player speed > 10 OR distance > 5000) — it freezes
	/// only while it's watched and the target stands still. "Rendered" here is on any player's screen with line of sight.
	/// </summary>
	void Observe()
	{
		var at = Target.WorldPosition;
		_targetVelocity = (at - _lastTargetPos) / .5f;
		_targetSpeed = _targetVelocity.WithZ( 0 ).Length;
		_lastTargetPos = at;
		foreach ( var p in Players() )
		{
			var to = Chest - p.EyePosition;
			if ( to.Length > 6000 || Vector3.Dot( p.EyeAngles.ToRotation().Forward, to.Normal ) < .72f ) continue;
			var sight = Scene.Trace.Ray( p.EyePosition, Chest ).IgnoreGameObjectHierarchy( p.GameObject ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" );
			if ( _carry.IsValid() ) sight = sight.IgnoreGameObjectHierarchy( _carry.GameObject );
			if ( !sight.Run().Hit ) { _seen = 0; break; }
		}
		_canMove = _seen > 5 || _targetSpeed > 10 * Cm || at.Distance( WorldPosition ) > 5000 * Cm;
	}

	/// <summary>with no specific target: 800 when the player runs (>500), after a slap or while fleeing; else by tier 800/400/350.</summary>
	float Speed()
	{
		if ( _slapped || _fleeing || _targetSpeed > 500 * Cm ) return 800 * Cm;
		return Tier( Rep( Scene ) ) switch { 0 => 800, 1 => 400, _ => 350 } * Cm;
	}

	/// <summary>The 100/150 cm door loops: an unlocked closed door it brushes against swings open.</summary>
	void OpenDoors()
	{
		foreach ( var door in Scene.GetAllComponents<VotvDoor>() )
		{
			if ( door.IsOpen || !door.Unlocked || door.Jammed || door.WorldPosition.Distance( WorldPosition ) > 150 * Cm ) continue;
			door.HostSetUnlocked( true );
			if ( _doorGoal == door ) { _doorGoal = null; if ( Behaviour == Mode.Door ) RunAway(); }
		}
	}

	/// <summary>The 0.5 s contact loop (100 cm sphere, nothing carried, no wall between): one slap, then it bolts.</summary>
	void Contact()
	{
		if ( _slapped || _carry.IsValid() ) return;
		var player = Target.WorldPosition;
		var flat = (player - WorldPosition).WithZ( 0 ).Length;
		if ( flat > 100 * Cm + 16 || MathF.Abs( player.z - WorldPosition.z ) > 80 ) return;
		if ( Scene.Trace.Ray( Chest, player + Vector3.Up * 40 ).IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( Target.GameObject ).WithoutTags( "player" ).Run().Hit ) return;
		// shortcut: VotV first snatches whatever the player holds; the held-item state lives in VotvInventory, so it only slaps.
		if ( Behaviour is Mode.Prank or Mode.Slap or Mode.Throw )
		{
			var tier = Tier( Rep( Scene ) );
			var forward = (player - WorldPosition).WithZ( 0 ).Normal;
			HostPunch( Scene, Target, forward * PunchSpeed[tier] * Cm + Vector3.Up * 60, PunchDamage[tier], true, Slaps );
			Reveal( .8f );
		}
		_slapped = true;
		RunAway();
	}

	void ChooseGoal()
	{
		if ( _fleeing ) { _goal = _fleeGoal; return; }
		if ( Behaviour == Mode.Lights && LightsGoal() ) return;
		if ( (Behaviour == Mode.Door || _doorGoal.IsValid()) && DoorGoal() ) return;
		if ( Behaviour is Mode.Prank or Mode.Throw or Mode.Steal )
		{
			// It also walks to props within 2500 cm (steal: only food).
			if ( _rescan <= 0 )
			{
				_rescan = 2;
				_props = Scene.GetAllComponents<Rigidbody>()
					.Where( b => b.WorldPosition.Distance( WorldPosition ) < 2500 * Cm && Grabbable( b ) && (Behaviour != Mode.Steal || IsFood( b.GameObject )) )
					.OrderBy( b => b.WorldPosition.Distance( WorldPosition ) ).Take( 8 ).ToList();
				if ( Behaviour == Mode.Steal && _props.Count == 0 ) Behaviour = LightsGoal() ? Mode.Lights : Mode.Door;
			}
			var prop = _props.FirstOrDefault( Grabbable );
			if ( prop.IsValid() && !_slapped ) { _goal = prop.WorldPosition; return; }
		}
		// Stalk from behind and to one side, then close in.
		var at = Target.WorldPosition;
		var forward = Target.EyeAngles.ToRotation().Forward.WithZ( 0 ).Normal;
		var right = Vector3.Cross( forward, Vector3.Up );
		var distance = (at - WorldPosition).WithZ( 0 ).Length;
		if ( Behaviour == Mode.Stalk && distance < 150 ) { _side = -_side; _goal = at - forward * 260 + right * _side * 200; return; }
		_goal = distance > 150 ? at - forward * 50 + right * _side * 40 : at;
	}

	bool LightsGoal()
	{
		if ( !_switchGoal.IsValid() )
		{
			var center = VotvEventDirector.BaseCenter( Scene );
			_switchGoal = Scene.GetAllComponents<VotvLightSwitch>().Where( s => s.On ).OrderBy( s => s.WorldPosition.Distance( center ) ).FirstOrDefault();
			if ( !_switchGoal.IsValid() ) return false;
		}
		_goal = _switchGoal.WorldPosition;
		if ( (_switchGoal.WorldPosition - WorldPosition).WithZ( 0 ).Length < 60 )
		{
			// The synced switch clicks on every machine.
			_switchGoal.On = !_switchGoal.On;
			_switchGoal = null;
			RunAway();
		}
		return true;
	}

	bool DoorGoal()
	{
		if ( !_doorGoal.IsValid() )
		{
			var center = Behaviour == Mode.Door ? VotvEventDirector.BaseCenter( Scene ) : WorldPosition;
			_doorGoal = Scene.GetAllComponents<VotvDoor>().Where( d => !d.IsOpen && d.Unlocked && !d.Jammed && (Behaviour == Mode.Door || d.WorldPosition.Distance( WorldPosition ) < 1000 * Cm) )
				.OrderBy( d => d.WorldPosition.Distance( center ) ).FirstOrDefault();
			if ( !_doorGoal.IsValid() ) { if ( Behaviour == Mode.Door ) Behaviour = Mode.Stalk; return false; }
		}
		_goal = _doorGoal.WorldPosition;
		return true;
	}

	/// <summary>Every 10 s: 50% per nearby object takes 5 damage, a random outsideAlien vocal, and it may go for a closed door.</summary>
	void Mischief()
	{
		foreach ( var go in Scene.FindInPhysics( new Sphere( Chest, 100 * Cm ) ).Select( g => g.GetComponentInParent<Rigidbody>()?.GameObject ?? g ).Distinct().ToList() )
		{
			if ( go.Tags.Has( "player" ) || go.Tags.Has( VotvNpcSync.NpcTag ) || Game.Random.Float() >= .5f ) continue;
			VotvShared.DamageProp?.Invoke( go, 5, go.WorldPosition );
		}
		// The vocal's odds and the door's aren't recovered; inferred.
		if ( Game.Random.Float() < .3f ) VotvAudio.PlayNetworked( Vocals[Game.Random.Int( 0, Vocals.Length - 1 )], Chest, 1, Game.Random.Float( .9f, 1.1f ), 2200 );
		if ( !_fleeing && !_doorGoal.IsValid() && Behaviour == Mode.Prank && Game.Random.Float() < .3f ) DoorGoal();
	}

	/// <summary>Every 0.01–0.05 s while idle: overlap r50 at its eyes (height jittered -50..100) for a loose prop to lift.</summary>
	void TryGrab()
	{
		var eyes = WorldPosition + Vector3.Up * (160 + Game.Random.Float( -50, 100 )) * Cm;
		foreach ( var go in Scene.FindInPhysics( new Sphere( eyes, 50 * Cm ) ) )
		{
			var body = go.GetComponentInParent<Rigidbody>();
			if ( !Grabbable( body ) || (Behaviour == Mode.Steal && !IsFood( body.GameObject )) ) continue;
			if ( Scene.GetAllComponents<VotvAriral>().Any( a => a != this && a._carry == body ) ) continue;
			_carry = body;
			_carryFrom = body.WorldPosition;
			body.MotionEnabled = false;
			_carried = 0;
			// Lifted over 0.5 s, then a beat: 0.5 s for food, 0–3 s for anything else.
			_carryUntil = .5f + (IsFood( body.GameObject ) ? .5f : Game.Random.Float( 0, 3 ));
			return;
		}
	}

	void Carry()
	{
		var hold = WorldPosition + Vector3.Up * 130 * Cm + WorldRotation.Forward * 45 * Cm;
		_carry.WorldPosition = Vector3.Lerp( _carryFrom, hold, MathF.Min( 1, _carried / .5f ) );
		Face( Target.WorldPosition - WorldPosition );
		if ( _carryUntil > 0 ) return;

		var body = _carry;
		_carry = null;
		var go = body.GameObject;
		if ( IsFood( go ) )
		{
			// Food: eat + swing, the prop is gone. fed starts at 8: shrimp -4, other food -1.
			var shrimp = IsShrimp( go );
			VotvAudio.PlayNetworked( EatSound, Chest, 1, 1, 1500 );
			VotvAudio.PlayNetworked( SwingSound, Chest, .7f, 1, 1200 );
			_fed -= shrimp ? 4 : 1;
			HostAddRep( Scene, shrimp ? 20 : 3 );
			go.Destroy();
			// shortcut: VotV drops a leftover (shrimp_e) at fed <= 0; that prop isn't in the catalog, so nothing is left.
			_props.Remove( body );
			return;
		}
		if ( IsPoo( go ) )
		{
			VotvAudio.PlayNetworked( PooScream, Chest, 1, 1, 2500 );
			HostAddRep( Scene, -20 );
		}
		Throw( body );
		RunAway();
	}

	/// <summary>
	/// Anything else is thrown at the player with lead: h = max(playerZ - startZ + 50, 0), flight time = distance /
	/// (0.8 × |v|), aim = player + player velocity × time. The ballistic velocity if |v| > 1000, else 2000 along the aim.
	/// </summary>
	void Throw( Rigidbody body )
	{
		body.MotionEnabled = true;
		body.Sleeping = false;
		var start = body.WorldPosition;
		var aim = Target.WorldPosition + Vector3.Up * 40;
		var time = MathF.Max( .15f, (aim - start).Length / (.8f * 2000 * Cm) );
		var lead = aim + _targetVelocity * time;
		var gravity = MathF.Abs( Scene.PhysicsWorld.Gravity.z );
		var velocity = (lead - start) / time + Vector3.Up * (.5f * gravity * time);
		var h = MathF.Max( lead.z - start.z + 50 * Cm, 0 );
		velocity = velocity.WithZ( MathF.Max( velocity.z, MathF.Sqrt( 2 * gravity * h ) ) );
		if ( velocity.Length <= 1000 * Cm ) velocity = (lead - start).Normal * 2000 * Cm;
		body.Velocity = velocity;
		body.AngularVelocity = Vector3.Cross( velocity.Normal, Vector3.Up ) * 8;
		VotvAudio.PlayNetworked( SwingSound, start, 1, Game.Random.Float( .9f, 1.1f ), 1500 );
		_thrown.Add( (body, 0) );
		Reveal( .6f );
	}

	/// <summary>A thrown prop that reaches a player knocks them about (inferred: VotV leaves this to physics impact damage).</summary>
	void TrackThrown()
	{
		for ( var i = _thrown.Count - 1; i >= 0; i-- )
		{
			var (body, age) = _thrown[i];
			if ( !body.IsValid() || age > 2.5f ) { _thrown.RemoveAt( i ); continue; }
			if ( body.Velocity.Length < 150 ) continue;
			var player = Players().FirstOrDefault( p => body.WorldPosition.Distance( p.WorldPosition + Vector3.Up * 40 ) < 36 );
			if ( !player.IsValid() ) continue;
			_thrown.RemoveAt( i );
			HostPunch( Scene, player, body.Velocity.Normal * 300 * Cm + Vector3.Up * 40, Math.Clamp( body.Mass * .5f, 2, 15 ), body.Mass >= 8, Thuds );
		}
	}

	/// <summary>runAway(): slapped, off to a random spot up to 10000 cm away, preferably away from the player.</summary>
	void RunAway()
	{
		if ( _fleeing ) return;
		_fleeing = true;
		_slapped = true;
		_arrived = 0;
		_canMove = true;
		Reveal( .5f );
		var away = (WorldPosition - Target.WorldPosition).WithZ( 0 );
		var direction = away.Length > 1 ? away.Normal : WorldRotation.Forward;
		_fleeGoal = WorldPosition + Rotation.FromYaw( Game.Random.Float( -60, 60 ) ) * direction * Game.Random.Float( 2500, 10000 ) * Cm;
		_goal = _fleeGoal;
	}

	void Reveal( float seconds )
	{
		Revealed = true;
		_revealEnd = seconds;
	}

	void Face( Vector3 direction )
	{
		if ( direction.WithZ( 0 ).Length < 1 ) return;
		WorldRotation = Rotation.Lerp( WorldRotation, Rotation.FromYaw( Rotation.LookAt( direction.WithZ( 0 ) ).Yaw() ), MathF.Min( 1, Time.Delta * 8 ) );
	}

	/// <summary>
	/// Walks on the ground (capsule r25, step 70), sidestepping what blocks it.
	/// shortcut: no navmesh on these maps; boxed in for 1.5 s it slips through, so it never stalls in a corner.
	/// </summary>
	void MoveTowards( Vector3 goal, float speed )
	{
		var position = WorldPosition;
		var flat = (goal - position).WithZ( 0 );
		if ( flat.Length < 6 ) { _stuck = 0; return; }
		var direction = flat.Normal;
		var step = MathF.Min( speed * Time.Delta, flat.Length );
		foreach ( var yaw in new[] { 0f, 35, -35, 70, -70, 110, -110 } )
		{
			var heading = Rotation.FromYaw( yaw * _side ) * direction;
			var next = position + heading * step;
			var blocked = Scene.Trace.Ray( position + Vector3.Up * 32, next + Vector3.Up * 32 + heading * 25 * Cm )
				.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", VotvNpcSync.NpcTag ).Run();
			if ( blocked.Hit && blocked.Body?.MotionEnabled != true ) continue;
			var ground = Scene.Trace.Ray( next + Vector3.Up * 70 * Cm, next + Vector3.Down * 200 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", VotvNpcSync.NpcTag ).Run();
			if ( !ground.Hit || ground.Normal.z < .5f || ground.HasTag( "water" ) ) continue;
			WorldPosition = ground.HitPosition;
			Face( heading );
			_stuck = 0;
			return;
		}
		if ( _stuck < 1.5f ) return;
		var slip = position + direction * step;
		var floor = Scene.Trace.Ray( slip + Vector3.Up * 70 * Cm, slip + Vector3.Down * 200 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", VotvNpcSync.NpcTag ).Run();
		WorldPosition = floor.Hit ? floor.HitPosition : slip;
		Face( direction );
	}

	protected override void OnDestroy()
	{
		// Dismissed mid-carry: drop it rather than leave it frozen in the air.
		if ( _carry.IsValid() && !IsProxy ) _carry.MotionEnabled = true;
		_carry = null;
	}

	// ---------------------------------------------------------------- punch (every machine)

	/// <summary>Host: player.punch on <paramref name="player"/>'s own machine, with the impact heard by everyone.</summary>
	internal static void HostPunch( Scene scene, PlayerController player, Vector3 velocity, float damage, bool knockdown, string[] sounds )
	{
		var sound = sounds[Game.Random.Int( 0, sounds.Length - 1 )];
		if ( VotvEventDirector.Find( scene ) is { } director ) director.PunchPlayer( player.GameObject.Id, velocity, damage, knockdown, sound );
		else ApplyPunch( scene, player.GameObject.Id, velocity, damage, knockdown, sound );
	}

	/// <summary>
	/// punch: ragdoll the player with the full-body velocity, then the damage. The victim hears the slap in 2D as in VotV;
	/// everyone else hears it where they stand.
	/// </summary>
	internal static void ApplyPunch( Scene scene, Guid playerId, Vector3 velocity, float damage, bool knockdown, string sound )
	{
		if ( !scene.IsValid() || scene.Directory.FindByGuid( playerId )?.GetComponent<PlayerController>() is not { } victim || !victim.IsValid() ) return;
		if ( !sound.StartsWith( "/Game/audio/effects/physics/impact/impact_bodyH_", StringComparison.Ordinal ) ) return;
		var mine = !victim.IsProxy;
		VotvAudio.Play( sound, mine ? victim.EyePosition : victim.WorldPosition + Vector3.Up * 50, 1, 1, mine ? 100000 : 1500 );
		if ( !mine ) return;
		velocity = velocity.ClampLength( 900 );
		if ( knockdown && VotvAtv.OnRiderEjected is { } ragdoll ) ragdoll( victim, velocity, "Something invisible slapped you!" );
		else if ( victim.Body.IsValid() ) victim.Body.Velocity += velocity;
		if ( damage > 0 ) VotvShared.DamagePlayer?.Invoke( Math.Clamp( damage, 0, 25 ), "Ariral" );
	}

	// ---------------------------------------------------------------- commands (host)

	static bool HostCommand( string name )
	{
		if ( !Networking.IsActive || Networking.IsHost ) return true;
		Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"{name}: host only." );
		return false;
	}

	static PlayerController LocalPlayer( Scene scene ) => scene.GetAllComponents<PlayerController>().Where( p => p.IsValid() && p.Active )
		.OrderBy( p => p.IsProxy ).FirstOrDefault();

	/// <summary><c>votv_ariral_spawn [prank|stalk|throw|slap|steal|lights|door]</c>: a cloaked Ariral behind you, now.</summary>
	[ConCmd( "votv_ariral_spawn" )]
	public static void SpawnCommand( string mode = "prank" )
	{
		if ( !HostCommand( "votv_ariral_spawn" ) ) return;
		var scene = Game.ActiveScene;
		if ( !Enum.TryParse<Mode>( (mode ?? "").Trim(), true, out var parsed ) ) parsed = Mode.Prank;
		if ( LocalPlayer( scene ) is not { } player ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_ariral_spawn: no player" ); return; }
		var ariral = HostSpawn( scene, parsed, player );
		Sandbox.Internal.GlobalGameNamespace.Log.Info( ariral.IsValid() ? $"An Ariral ({parsed}) is somewhere behind you." : "votv_ariral_spawn failed" );
	}

	/// <summary><c>votv_ariral_rep [0..100]</c>: shows, or sets, reputation (50 = VotV's 0; tiers at 12.5/37.5/62.5/87.5).</summary>
	[ConCmd( "votv_ariral_rep" )]
	public static void RepCommand( string value = "" )
	{
		var scene = Game.ActiveScene;
		var director = VotvEventDirector.Find( scene );
		if ( director is null ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_ariral_rep: load a VotV map first." ); return; }
		if ( !string.IsNullOrWhiteSpace( value ) )
		{
			if ( !HostCommand( "votv_ariral_rep" ) ) return;
			if ( !float.TryParse( value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var shown ) ) return;
			director.ArirReputation = Math.Clamp( shown, 0, 100 ) * 2 - 100;
		}
		var rep = director.ArirReputation;
		Sandbox.Internal.GlobalGameNamespace.Log.Info( $"Ariral reputation {(rep + 100) / 2:0.#}/100 (VotV {rep:0.#}), tier {Tier( rep )}: {TierNames[Tier( rep )]}" );
	}

	/// <summary><c>votv_ariral_clear</c>: dismisses every Ariral.</summary>
	[ConCmd( "votv_ariral_clear" )]
	public static void ClearCommand()
	{
		if ( !HostCommand( "votv_ariral_clear" ) ) return;
		var all = Game.ActiveScene.GetAllComponents<VotvAriral>().ToList();
		foreach ( var a in all ) a.GameObject.Destroy();
		Sandbox.Internal.GlobalGameNamespace.Log.Info( $"Dismissed {all.Count} Ariral." );
	}
}
