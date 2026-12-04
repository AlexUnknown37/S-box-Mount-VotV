using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvKerfurOmega : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// Kerfur-Omega, VotV's kerfurOmega_C character (docs/brains-and-power.md §2.3). No battery. Host-run commands from
/// enum_kerfurCommand: follow, idle, patrol, fix servers, satellite report and transformers, plus off. Walks 200 cm/s,
/// runs up to 800 by distance to its goal, steps 66 cm and opens unlocked doors it walks up to.
/// </summary>
[Title( "VotV Kerfur-Omega" ), Category( "Voices of the Void" ), Icon( "smart_toy" )]
public sealed partial class VotvKerfurOmega : Component, Component.IPressable, IVotvRobot
{
	public enum Command { Off, Idle, Follow, Patrol, FixServers, Report, Transformers }

	const float Cm = UnrealSpace.Scale;
	const string Mesh = "/Game/meshes/kerfurAnthro/sk/kerfurOmegaV1";
	const string AnimIdle = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a_idle";
	const string AnimWalk = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a_walk";
	const string AnimRun = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a_run";
	const string AnimPat = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a2_pat";
	const string AnimFix = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a_serverFix";
	const string AnimReport = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a_gatherReport";
	const string AnimGive = "/Game/meshes/kerfurAnthro/sk/anim/kerfurOmegaV1_a_givePaper";
	/// <summary>kerfurO / _p / _r skins; which instance is which colour is inferred from the wheeled kerfus order.</summary>
	static readonly string[] Skins = { "/Game/meshes/kerfurAnthro/inst_kerfurOmega_sk", "/Game/meshes/kerfurAnthro/inst_kerfurOmega_sk1", "/Game/meshes/kerfurAnthro/inst_kerfurOmega_sk2" };
	const float Walk = 200 * Cm, Run = 800 * Cm;
	public const int MaxInScene = 4;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public Command State { get; set; } = Command.Follow;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Variant { get; set; }
	/// <summary>Mid-task (fixing, gathering a report, resetting a transformer).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Busy { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Pets { get; set; }
	/// <summary>Bumped when a task finishes, for the pleased face.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Done { get; set; }
	/// <summary>True while driven from the laptop Cams tab (Button_camC).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool RemoteControl { get; set; }
	/// <summary>Remote control speed in cm/s (200..800, set by Slider_camY).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float RemoteSpeed { get; set; } = 400;
#pragma warning restore CS0618

	public string MenuTitle => $"Kerfur-Omega ({StateName})";
	string StateName => State switch
	{
		Command.Off => "Turned off", Command.Idle => "Waiting", Command.Follow => "Following", Command.Patrol => "Patrolling",
		Command.FixServers => "Fixing servers", Command.Report => "Getting the satellite report", _ => "Checking transformers",
	};

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => new( MenuTitle, "smart_toy", "E: commands" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestCommand( State == Command.Off ? "on" : "follow" );
		return true;
	}

	public void AddMenu( List<(string Label, Action Run)> menu )
	{
		void Add( string label, string command ) => menu.Add( (label, () => RequestCommand( command )) );
		if ( State == Command.Off ) { Add( "Turn On", "on" ); return; }
		// VotV offers only Turn_off while it's on a job (states 3, 4, 5).
		if ( State is not (Command.FixServers or Command.Report or Command.Transformers) )
		{
			Add( "Follow Me", "follow" );
			Add( "Wait Here", "idle" );
			Add( "Patrol", "patrol" );
			Add( "Fix Servers", "fix" );
			menu.Add( ("Get Report (Hashcodes)", () =>
			{
				// Get_reports needs a held non-ZIP floppy; Omega takes it and tosses it back with the blocks.
				if ( VotvShared.HeldItemKind?.Invoke() != VotvItemKind.Floppy ) { VotvShared.ShowToast( "You need to hold a proper floppy disc" ); return; }
				VotvShared.ConsumeHeldItem?.Invoke();
				RequestCommand( "report" );
			}) );
			Add( "Check Transformers", "transformer" );
			Add( "Pet", "pet" );
		}
		Add( "Turn Off", "off" );
	}

	[Rpc.Host]
	public void RequestCommand( string command )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfurOmega>()?.GetMethod( nameof( RequestCommand ) );
		if ( method == null ) { if ( Networking.IsHost ) HostCommand( command ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestCommand ), TypeName = typeof( VotvKerfurOmega ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostCommand( command )
		};
		__rpc_Wrapper( in wrapped, command );
#else
		HostCommand( command );
#endif
	}

	// ---------------------------------------------------------------- host brain

	PlayerController commander;
	GameObject target;
	Vector3 patrolPoint;
	bool hasPatrolPoint, fixedAny;
	TimeUntil workDone, wait, nextDoors;
	TimeSince stalled;
	readonly VotvRobots.Progress progress = new();
	readonly Queue<(Signals.Dish Dish, Vector3 At)> stops = new();
	/// <summary>The floppy Omega carries during a report (floppyData / floppyReadWrites).</summary>
	Signals.Floppy reportFloppy;
	bool reportReady;

	void HostCommand( string command )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		var busy = State is Command.FixServers or Command.Report or Command.Transformers;
		if ( State == Command.Off && command != "on" ) return;
		if ( busy && command != "off" ) return;
		if ( caller.IsValid() ) commander = caller;
		switch ( command )
		{
			case "on": Meow(); Set( Command.Follow ); break;
			case "off": VotvAudio.PlayNetworked( "beep", WorldPosition, .6f ); Set( Command.Off ); break;
			case "follow": Set( Command.Follow ); break;
			case "idle": Set( Command.Idle ); break;
			case "patrol": Set( Command.Patrol ); break;
			case "fix": fixedAny = false; Set( Command.FixServers ); break;
			case "transformer": Set( Command.Transformers ); break;
			case "report": StartReport(); break;
			case "pet":
				// pat: a montage whose meow notifies purr it along; it stops where it stands.
				Pets++;
				Meow();
				break;
		}
	}

	void Set( Command state )
	{
		State = state;
		(Busy, target, hasPatrolPoint, wait) = (false, null, false, 0);
		progress.Reset();
		VotvRobots.Release( GameObject );
		if ( state != Command.Report ) { stops.Clear(); reportReady = false; if ( reportFloppy != null ) TossReport(); }
		if ( state == Command.Off ) RemoteControl = false;
	}

	float rcForward, rcTurn;
	bool rcJump, rcSprint;
	TimeSince sinceRcInput = 99;

	[Rpc.Host]
	public void RequestRemoteControl( bool on )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfurOmega>()?.GetMethod( nameof( RequestRemoteControl ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestRemoteControl ), TypeName = typeof( VotvKerfurOmega ).FullName,
				Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostRemoteControl( on )
			};
			__rpc_Wrapper( in wrapped, on );
			return;
		}
#endif
		HostRemoteControl( on );
	}

	void HostRemoteControl( bool on )
	{
		if ( !Networking.IsHost ) return;
		RemoteControl = on && State != Command.Off;
		if ( !RemoteControl ) (rcForward, rcTurn, rcJump, rcSprint) = (0, 0, false, false);
		else VotvRobots.Release( GameObject );
	}

	[Rpc.Host]
	public void RequestRemoteSpeed( float speedCm )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfurOmega>()?.GetMethod( nameof( RequestRemoteSpeed ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestRemoteSpeed ), TypeName = typeof( VotvKerfurOmega ).FullName,
				Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => { if ( Networking.IsHost && float.IsFinite( speedCm ) ) RemoteSpeed = Math.Clamp( speedCm, 200, 800 ); }
			};
			__rpc_Wrapper( in wrapped, speedCm );
			return;
		}
#endif
		if ( Networking.IsHost && float.IsFinite( speedCm ) ) RemoteSpeed = Math.Clamp( speedCm, 200, 800 );
	}

	[Rpc.Host]
	public void RequestRemoteInput( float forward, float turn, bool jump, bool sprint )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfurOmega>()?.GetMethod( nameof( RequestRemoteInput ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestRemoteInput ), TypeName = typeof( VotvKerfurOmega ).FullName,
				Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostRemoteInput( forward, turn, jump, sprint )
			};
			__rpc_Wrapper( in wrapped, forward, turn, jump, sprint );
			return;
		}
#endif
		HostRemoteInput( forward, turn, jump, sprint );
	}

	void HostRemoteInput( float forward, float turn, bool jump, bool sprint )
	{
		if ( !Networking.IsHost || State == Command.Off || !RemoteControl ) return;
		rcForward = float.IsFinite( forward ) ? Math.Clamp( forward, -1, 1 ) : 0;
		rcTurn = float.IsFinite( turn ) ? Math.Clamp( turn, -1, 1 ) : 0;
		rcSprint = sprint;
		if ( jump ) rcJump = true;
		sinceRcInput = 0;
	}

	void SyncCamera( bool active )
	{
		var cam = Components.Get<VotvSecurityCamera>( FindMode.EverythingInDescendants );
		if ( cam.IsValid() && cam.Active != active ) cam.Active = active;
	}

	void Meow() => VotvAudio.PlayNetworked( $"/Game/audio/effects/kerfur2meow-0{Random.Shared.Next( 1, 4 )}", WorldPosition + Vector3.Up * 180 * Cm, .5f, 1, 900 );

	void Finish( string message )
	{
		Done++;
		if ( message is not null ) VotvRobots.Say( message );
		Set( Command.Follow );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || GetComponent<CharacterController>() is not { } cc ) return;
		var dt = Time.Delta;
		if ( !commander.IsValid() ) commander = VotvRobots.NearestPlayer( Scene, WorldPosition );
		SyncCamera( State != Command.Off );
		if ( State != Command.Off && nextDoors <= 0 ) { nextDoors = .5f; VotvRobots.OpenDoors( Scene, WorldPosition, 100 * Cm ); }

		if ( RemoteControl && State != Command.Off )
		{
			if ( sinceRcInput > .35f ) (rcForward, rcTurn, rcSprint) = (0, 0, false);
			if ( MathF.Abs( rcTurn ) > .01f ) WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() - rcTurn * 145 * dt );
			var rcSpd = (rcSprint ? Run : Math.Clamp( RemoteSpeed, 200, 800 ) * Cm) * rcForward;
			var wish = WorldRotation.Forward * rcSpd;
			if ( rcJump )
			{
				rcJump = false;
				if ( cc.IsOnGround ) cc.Punch( Vector3.Up * 260 );
			}
			var z = cc.IsOnGround ? 0 : cc.Velocity.z + Scene.PhysicsWorld.Gravity.z * dt;
			cc.Velocity = Vector3.Lerp( cc.Velocity.WithZ( 0 ), wish, Math.Min( 1, dt * 8 ) ).WithZ( z );
			cc.Move();
			return;
		}

		Vector3? goal = null;
		float accept = 100 * Cm, speed = Walk;
		switch ( State )
		{
			case Command.Follow when commander.IsValid():
				(goal, accept) = (commander.WorldPosition, 100 * Cm);
				break;
			case Command.Idle:
				if ( VotvRobots.NearestPlayer( Scene, WorldPosition ) is { } near && near.WorldPosition.Distance( WorldPosition ) < 400 ) Face( near.WorldPosition, dt );
				break;
			case Command.Patrol:
				// A random point within 2000 cm of the player, then a 2–5 s wait.
				if ( wait > 0 ) break;
				if ( !hasPatrolPoint ) (patrolPoint, hasPatrolPoint) = (PatrolPoint(), true);
				(goal, accept) = (patrolPoint, 50 * Cm);
				if ( Arrived( patrolPoint, accept ) || progress.GaveUp( GameObject, Flat( patrolPoint ), 8 ) ) { hasPatrolPoint = false; wait = 2 + 3 * Random.Shared.NextSingle(); goal = null; }
				break;
			case Command.FixServers:
				goal = FixServers( ref accept );
				break;
			case Command.Report:
				goal = Report( ref accept );
				break;
			case Command.Transformers:
				goal = Transformers( ref accept );
				break;
		}
		if ( goal is { } g && State != Command.Patrol ) speed = MathX.Lerp( Walk, Run, Math.Clamp( Flat( g ) - 250 * Cm, 0, 750 * Cm ) / (750 * Cm) );
		Move( cc, goal, accept, speed, dt );
	}

	float Flat( Vector3 at ) => WorldPosition.WithZ( 0 ).Distance( at.WithZ( 0 ) );
	bool Arrived( Vector3 at, float accept ) => Flat( at ) < accept || (Flat( at ) < accept * 2.5f && stalled > 2);

	Vector3 PatrolPoint()
	{
		var around = commander.IsValid() ? commander.WorldPosition : WorldPosition;
		var angle = Random.Shared.NextSingle() * MathF.Tau;
		var point = around + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0 ) * Random.Shared.NextSingle() * 2000 * Cm;
		var ground = Scene.Trace.Ray( point + Vector3.Up * 200, point + Vector3.Down * 400 ).IgnoreGameObjectHierarchy( GameObject ).Run();
		return ground.Hit ? ground.HitPosition : around;
	}

	/// <summary>fix: the nearest unclaimed broken rack; a 3 s serverFix there, 1 s, then the next. None → follow.</summary>
	Vector3? FixServers( ref float accept )
	{
		if ( wait > 0 ) return null;
		if ( Busy )
		{
			if ( workDone > 0 ) return null;
			Busy = false;
			if ( target?.GetComponent<VotvServerRack>() is { } fixedRack && fixedRack.RepairByRobot() )
			{
				fixedAny = true;
				Done++;
				VotvRobots.Say( $"Kerfur-Omega repaired server {fixedRack.Name}!" );
			}
			(target, wait) = (null, 1);
			VotvRobots.Release( GameObject );
			return null;
		}
		var rack = target?.GetComponent<VotvServerRack>();
		if ( rack is not { IsDown: true } )
		{
			rack = VotvServerRack.FindNearestBroken( Scene, WorldPosition, r => VotvRobots.ClaimedByOther( r.GameObject, GameObject ) || progress.Ignored( r.GameObject ) );
			if ( rack is null )
			{
				Finish( fixedAny ? "Kerfur-Omega: all servers are fixed!" : "Kerfur-Omega cannot find a broken server" );
				return null;
			}
			target = rack.GameObject;
			progress.Reset();
			VotvRobots.Claim( target, GameObject );
		}
		accept = 100 * Cm;
		if ( progress.GaveUp( target, Flat( rack.WorldPosition ), 20 ) ) { target = null; return null; }
		if ( !Arrived( rack.WorldPosition, accept ) ) return rack.WorldPosition;
		// fixServer montage: servOff/servOn notifies, then fix().
		(Busy, workDone) = (true, 3);
		VotvAudio.PlayNetworked( "server_fix", rack.WorldPosition, .7f, 1, 600 );
		VotvAudio.PlayNetworked( $"/Game/audio/effects/sparkLong-0{Random.Shared.Next( 1, 5 )}", rack.WorldPosition + Vector3.Up * 40, .5f, 1, 700 );
		return null;
	}

	/// <summary>transformer: a broken field transformer (cycle 0); fullFix() it within 200 cm, 2 s, repeat. None → follow.</summary>
	Vector3? Transformers( ref float accept )
	{
		if ( wait > 0 ) return null;
		var sim = VotvReceiver.Of( Scene )?.Simulation;
		if ( Busy )
		{
			if ( workDone > 0 ) return null;
			Busy = false;
			if ( target?.GetComponent<VotvTransformer>() is { } tr && sim is not null )
			{
				sim.ResetTransformer( tr.Index );
				Done++;
				VotvRobots.Say( $"Kerfur-Omega restarted transformer TR{tr.Index + 1}!" );
			}
			(target, wait) = (null, 2);
			VotvRobots.Release( GameObject );
			return null;
		}
		var current = target?.GetComponent<VotvTransformer>();
		if ( current is null )
		{
			float Charge( VotvTransformer t ) => sim is not null && t.Index < sim.Transformers.Count ? sim.Transformers[t.Index] : 100;
			current = Scene.GetAllComponents<VotvTransformer>()
				.Where( t => Charge( t ) <= 0 && !VotvRobots.ClaimedByOther( t.GameObject, GameObject ) && !progress.Ignored( t.GameObject ) )
				.MinBy( Charge );
			if ( current is null ) { Finish( "Kerfur-Omega: the transformers are fine" ); return null; }
			target = current.GameObject;
			progress.Reset();
			VotvRobots.Claim( target, GameObject );
		}
		accept = 200 * Cm;
		if ( progress.GaveUp( target, Flat( current.WorldPosition ), 30 ) ) { target = null; return null; }
		if ( !Arrived( current.WorldPosition, accept ) ) return current.WorldPosition;
		// The montage's fix notify plays break_drive_cue and fullFix()es it.
		(Busy, workDone) = (true, 2);
		VotvAudio.PlayNetworked( "server_fix", current.WorldPosition, .8f, 1, 800 );
		return null;
	}

	/// <summary>
	/// Get_reports (findTask / doTask): with the player's floppy, walk to each of today's requiredDishes (gamemode.dishs
	/// order) still undelivered, append its getFloppyData() block while read-writes last, then toss the disc back.
	/// shortcut: the held disc's tier and blocks aren't readable through VotvShared, so it comes back as a fresh red disc.
	/// </summary>
	void StartReport()
	{
		var sim = VotvReceiver.Of( Scene )?.Simulation;
		reportFloppy = new Signals.Floppy { Type = 0, ReadWrites = Signals.Floppy.DefaultReadWrites( 0 ) };
		if ( sim is null ) { Finish( "Kerfur-Omega: there's no satellite network on this map" ); return; }
		Set( Command.Report );
		var consoles = Scene.GetAllComponents<VotvComputer>().Where( c => c.Station == "Terminal" ).ToList();
		var dishes = Scene.GetAllComponents<VotvDish>().ToList();
		foreach ( var data in sim.Dishes.Where( d => sim.Task.Active && sim.Task.RequiredDishes.Contains( d.Index ) ) )
		{
			var dish = dishes.FirstOrDefault( d => sim.FindDish( d.Actor ?? "" ) == data );
			if ( dish is null ) continue;
			var hut = consoles.Where( c => c.WorldPosition.Distance( dish.WorldPosition ) < 1500 ).MinBy( c => c.WorldPosition.Distance( dish.WorldPosition ) );
			stops.Enqueue( (data, hut?.WorldPosition ?? dish.WorldPosition) );
		}
		if ( stops.Count == 0 ) { TossReport(); Finish( "Kerfur-Omega: there are no satellites to report today" ); }
	}

	Vector3? Report( ref float accept )
	{
		if ( Busy )
		{
			if ( workDone > 0 ) return null;
			Busy = false;
			var stop = stops.Dequeue();
			if ( reportFloppy is { ReadWrites: > 0 } )
			{
				reportFloppy.Blocks.Add( Signals.DailyTask.FloppyBlock( stop.Dish.Name, stop.Dish.Hashcode ) );
				reportFloppy.ReadWrites--;
			}
			reportReady = stops.Count == 0;
			progress.Reset();
			return null;
		}
		if ( reportReady )
		{
			// Back to the player; within 200 cm the givePaper toss.
			if ( !commander.IsValid() ) return null;
			accept = 200 * Cm;
			if ( !Arrived( commander.WorldPosition, accept ) ) return commander.WorldPosition;
			TossReport();
			Finish( "Kerfur-Omega returned with the satellite report!" );
			return null;
		}
		var (_, at) = stops.Peek();
		accept = 100 * Cm;
		if ( progress.GaveUp( GameObject, Flat( at ), 40 ) )
		{
			// Unreachable console: note it and move on.
			stops.Dequeue();
			reportReady = stops.Count == 0;
			return null;
		}
		if ( !Arrived( at, accept ) ) return at;
		// gatherReport montage at 1.25x, then a 1 s pause.
		(Busy, workDone) = (true, 3);
		VotvAudio.PlayNetworked( "terminal", at, .6f, 1, 500 );
		return null;
	}

	/// <summary>Omega spawns the disc (floppyFromType, data and readWrites set) and tosses it: 25 cm up, velocity (fwd + (0,0,4))·100.</summary>
	void TossReport()
	{
		var floppy = reportFloppy;
		reportFloppy = null;
		if ( floppy is null ) return;
		VotvReceiver.SpawnFloppy( floppy, WorldPosition + Vector3.Up * (160 + 25) * Cm, WorldRotation, (WorldRotation.Forward + Vector3.Up * 4) * 100 * Cm );
		VotvAudio.PlayNetworked( "pickup", WorldPosition, .7f );
	}

	void Face( Vector3 at, float dt )
	{
		var dir = (at - WorldPosition).WithZ( 0 );
		if ( dir.Length < 1 ) return;
		WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( dir.Normal ), Math.Min( 1, dt * 6 ) );
	}

	void Move( CharacterController cc, Vector3? goal, float accept, float speed, float dt )
	{
		var wish = Vector3.Zero;
		if ( goal is { } g && Flat( g ) > accept )
		{
			var to = (g - WorldPosition).WithZ( 0 ).Normal;
			// Sweep just over the 66 cm step so stairs and kerbs don't count as walls.
			wish = VotvRobots.Avoid( Scene, GameObject, WorldPosition + Vector3.Up * (66 * Cm + 10), to, 8, 30 ) * speed;
			Face( WorldPosition + wish, dt );
		}
		var flat = cc.Velocity.WithZ( 0 );
		if ( wish.IsNearZeroLength || flat.Length > wish.Length * .3f ) stalled = 0;
		// shortcut: no navmesh, so a robot wedged for 1.5 s hops; VotV paths with AIMoveTo instead.
		if ( stalled > 1.5f && cc.IsOnGround ) { cc.Punch( Vector3.Up * 260 + Rotation.FromYaw( Random.Shared.Next( 2 ) == 0 ? 90 : -90 ) * WorldRotation.Forward * 80 ); stalled = 0; }
		var z = cc.IsOnGround ? 0 : cc.Velocity.z + Scene.PhysicsWorld.Gravity.z * dt;
		cc.Velocity = Vector3.Lerp( flat, wish, Math.Min( 1, dt * 8 ) ).WithZ( z );
		cc.Move();
	}

	// ---------------------------------------------------------------- every machine: looks and face

	int shownVariant = -1, shownPets, shownDone;
	GameObject visual;
	VotvAnimator animator;
	string playingAnim;
	Vector3 lastAnimPos;
	float animSpeed;
	VotvRobots.FaceScreen face;
	TimeSince sincePet = 10, sinceDone = 10;

	protected override void OnUpdate()
	{
		if ( shownVariant != Variant )
		{
			shownVariant = Variant;
			if ( visual.IsValid() ) visual.Destroy();
			face?.Destroy();
			// kerfurOmega_C turns its mesh -90 yaw: the asset faces Unreal +Y, so yaw 90 here faces +X.
			visual = VotvRobots.AnimatedVisual( GameObject, Mesh, Skins[Math.Clamp( Variant, 0, Skins.Length - 1 )], AnimIdle, Rotation.FromYaw( 90 ), out animator );
			playingAnim = AnimIdle;
			lastAnimPos = WorldPosition;
			animSpeed = 0;
			face = new VotvRobots.FaceScreen( GameObject, new Vector3( 13.5f, 0, 186 ) * Cm, 22 * Cm, VotvRobots.Tint( VotvKerfur.Colors[Math.Clamp( Variant, 0, 2 )] ) );
		}
		if ( Pets != shownPets ) { shownPets = Pets; sincePet = 0; }
		if ( Done != shownDone ) { shownDone = Done; sinceDone = 0; }
		if ( animator.IsValid() )
		{
			var rawSpeed = Time.Delta > 0 ? (WorldPosition - lastAnimPos).WithZ( 0 ).Length / Time.Delta : 0;
			lastAnimPos = WorldPosition;
			animSpeed = MathX.Lerp( animSpeed, rawSpeed, Math.Min( 1, Time.Delta * 12 ) );

			string nextAnim;
			bool loop = true;
			float rate = 1f;
			if ( State == Command.Off ) { nextAnim = AnimIdle; rate = 0f; }
			else if ( sincePet < 3.5f ) { nextAnim = AnimPat; loop = false; }
			else if ( sinceDone < 1.2f ) { nextAnim = AnimGive; loop = false; }
			else if ( Busy ) { nextAnim = State == Command.Report ? AnimReport : AnimFix; }
			else if ( animSpeed > 260 * Cm ) { nextAnim = AnimRun; rate = Math.Clamp( animSpeed / (Run * 0.55f), 0.75f, 1.6f ); }
			else if ( animSpeed > 12 * Cm ) { nextAnim = AnimWalk; rate = Math.Clamp( animSpeed / Walk, 0.6f, 1.5f ); }
			else { nextAnim = AnimIdle; }

			if ( nextAnim != playingAnim )
			{
				animator.Play( nextAnim, loop, rate );
				playingAnim = nextAnim;
			}
			else
			{
				animator.Loop = loop;
				animator.PlaybackRate = rate;
			}
			face?.FollowBone( animator, "head", new Vector3( 0, 13.5f, 186 ) );
		}
		face?.Show( State == Command.Off ? "" : sincePet < 2 ? "UwU" : sinceDone < 2.5f ? "^ω^" : Busy ? ">_<"
			: State is Command.FixServers or Command.Report or Command.Transformers ? "o_o" : sincePet < 4 ? "^_^" : ":3" );
	}

	protected override void OnDestroy()
	{
		face?.Destroy();
		if ( Networking.IsHost ) VotvRobots.Release( GameObject );
	}

	// ---------------------------------------------------------------- spawning

	/// <summary>Host: a networked Kerfur-Omega standing at a ground point, following. Null if refused.</summary>
	internal static GameObject HostSpawn( Scene scene, Vector3 point, float yaw, int variant )
	{
		if ( !Networking.IsHost || scene.GetAllComponents<VotvKerfurOmega>().Count() >= MaxInScene ) return null;
		using var scope = scene.Push();
		var go = new GameObject( false, "Kerfur-Omega" ) { NetworkMode = NetworkMode.Object, WorldPosition = point, WorldRotation = Rotation.FromYaw( yaw ) };
		go.Tags.Add( "votv-npc" );
		// CollisionCylinder r20 half-height 80, MaxStepHeight 66, walkable 75°.
		var cc = go.AddComponent<CharacterController>();
		(cc.Radius, cc.Height, cc.StepHeight, cc.GroundAngle) = (20 * Cm, 160 * Cm, 66 * Cm, 75);
		var capsule = go.AddComponent<CapsuleCollider>();
		(capsule.Start, capsule.End, capsule.Radius) = (Vector3.Up * 20 * Cm, Vector3.Up * 190 * Cm, 20 * Cm);
		var omega = go.AddComponent<VotvKerfurOmega>();
		omega.Variant = Math.Clamp( variant, 0, Skins.Length - 1 );
		omega.commander = VotvRpcGuard.Caller( scene );
		// Built-in head camera (spec §1.3: prop_camera_good at head, 704x576 @ 24 fps).
		var camGo = new GameObject( go, true, "Kerfur-Omega camera" ) { LocalPosition = new Vector3( 22, 0, 186 ) * Cm };
		var cam = camGo.AddComponent<VotvSecurityCamera>();
		(cam.AttachedToRobot, cam.Tier, cam.Active, cam.CamName) = (true, "good", true, $"Kerfur-O ({VotvKerfur.Colors[omega.Variant]})");
		go.Enabled = true;
		if ( Networking.IsActive ) go.NetworkSpawn();
		omega.Meow();
		// prop_kerfurOmega ReceiveBeginPlay (108): progressAchievement('kerfuro'); the port has no separate prop stage.
		VotvAdvancements.Record( scene, "kerfuro" );
		VotvAudio.PlayNetworked( "pickup", point );
		return go;
	}

	[ConCmd( "votv_kerfur_omega_spawn" )]
	public static void SpawnCommand( string color = "blue" ) => VotvRobots.SpawnInFront( true, Math.Clamp( Array.IndexOf( VotvKerfur.Colors, color.ToLowerInvariant() ), 0, 2 ) );
}
