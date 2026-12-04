using System;
using Sandbox.UI;
using Sandbox.UI.Construct;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvKerfur : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>A helper robot that puts its own commands in VotvInteract's E menu.</summary>
internal interface IVotvRobot
{
	string MenuTitle { get; }
	void AddMenu( List<(string Label, Action Run)> menu );
}

/// <summary>
/// Wheeled Kerfur, VotV's p_kerfus_C (docs/brains-and-power.md §2.2). Host-run brain: drives to the nearest broken
/// server rack and fixes it (5 s task, within 75 cm), otherwise follows the nearest player. Battery drains over 3000 s
/// while on and charges over 500 s while its rear cord sits in a powered <see cref="VotvPowerSocket"/>.
/// p_kerfus only sets <c>charging</c> on cordPlugged: nothing stops it driving, so a switched-on Kerfur stays on its
/// 300 cm leash only while what it follows stays close, and pulls its own plug out at 460 cm (<see cref="VotvPowerCord"/>).
/// </summary>
[Title( "VotV Kerfur" ), Category( "Voices of the Void" ), Icon( "smart_toy" )]
public sealed partial class VotvKerfur : Component, Component.IPressable, IVotvRobot
{
	public enum Mode { Off, Idle, SeekingServer, FixingServer, Charging, Stuck }

	const float Cm = UnrealSpace.Scale;
	const string Mesh = "/Game/meshes/kerfus/kerfus";
	const string Anim = "/Game/meshes/kerfus/kerfus_Anim";
	/// <summary>kerfus types 0..2 (blue, pink, red) select inst_kerfus, 1, 2; yellow (p_kerfus_y) → inst_kerfus3 is inferred.</summary>
	static readonly string[] Skins = { "/Game/meshes/kerfus/inst_kerfus", "/Game/meshes/kerfus/inst_kerfus1", "/Game/meshes/kerfus/inst_kerfus2", "/Game/meshes/kerfus/inst_kerfus3" };
	internal static readonly string[] Colors = { "blue", "pink", "red", "yellow" };
	/// <summary>VotV drives a wheel torque (wheelSpeed 75000), not a speed; this cruise speed is a guess.</summary>
	const float Speed = 150 * Cm;
	public const int MaxInScene = 6;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool IsOn { get; set; }
	/// <summary>VotV energy, 0..100.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Battery { get; set; } = 100;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public Mode State { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Variant { get; set; }
	/// <summary>Bumped by the host on every pat, so every machine shows the happy face.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Pets { get; set; }
	/// <summary>True while driven from the laptop Cams tab (Button_camC).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool RemoteControl { get; set; }
#pragma warning restore CS0618

	public string MenuTitle => $"Kerfur ({(IsOn ? "ON" : "OFF")} · Battery {Battery:0}% · {StateName})";
	string StateName => State switch
	{
		Mode.SeekingServer => "Going to a broken server", Mode.FixingServer => "Fixing server",
		Mode.Stuck => "Stuck", Mode.Off => "Off", _ => "Idle",
	} + (Cord is not { IsPluggedIn: true } plugged ? "" : plugged.IsPowered ? " · Charging..." : " · Plugged in, no power");

	VotvPowerCord cord;
	VotvPowerCord Cord => cord.IsValid() ? cord : (cord = VotvPowerCord.ForAppliance( GameObject ));

	// ---------------------------------------------------------------- menu and use

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => new( MenuTitle, "smart_toy", IsOn ? "E: menu (Turn off, Pat)" : "E: Activate" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestCommand( "toggle" );
		return true;
	}

	public void AddMenu( List<(string Label, Action Run)> menu )
	{
		// enum_interactionActions: active → Activate (toggle), Pat; inactive → Activate only (needs energy).
		menu.Add( (IsOn ? "Turn Off" : Battery > 0 ? "Turn On" : "Turn On (battery empty: plug it in)", () => RequestCommand( "toggle" )) );
		if ( IsOn ) menu.Add( ("Pet", () => RequestCommand( "pet" )) );
	}

	[Rpc.Host]
	public void RequestCommand( string command )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfur>()?.GetMethod( nameof( RequestCommand ) );
		if ( method == null ) { if ( Networking.IsHost ) HostCommand( command ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestCommand ), TypeName = typeof( VotvKerfur ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostCommand( command )
		};
		__rpc_Wrapper( in wrapped, command );
#else
		HostCommand( command );
#endif
	}

	int patStreak;
	TimeSince sincePat = 10;

	void HostCommand( string command )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		switch ( command )
		{
			case "toggle":
				if ( IsOn ) SetOn( false );
				else if ( Battery > 0 ) SetOn( true );
				else VotvAudio.PlayNetworked( "deny", WorldPosition, .6f );
				break;
			case "pet" when IsOn:
				// Each pat raises the meow pitch toward 2.0; the streak resets after a 0.25 s gap.
				patStreak = sincePat > .25f ? 1 : patStreak + 1;
				sincePat = 0;
				Pets++;
				// K1: over 50 pets in a streak causes an overload explosion and shutdown.
				if ( patStreak > 50 )
				{
					patStreak = 0;
					VotvAudio.PlayNetworked( "/Game/audio/effects/explosion_Cue", WorldPosition, 1f, 1.1f, 1500 );
					VotvRobots.Say( "Kerfur overheated from too many pets!" );
					SetOn( false );
					break;
				}
				Meow( MathX.Lerp( Pitch, 2f, Math.Min( patStreak, 50 ) / 50f ) );
				break;
		}
	}

	float rcForward, rcTurn;
	bool rcJump;
	TimeSince sinceRcInput = 99;

	[Rpc.Host]
	public void RequestRemoteControl( bool on )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfur>()?.GetMethod( nameof( RequestRemoteControl ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestRemoteControl ), TypeName = typeof( VotvKerfur ).FullName,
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
		RemoteControl = on && IsOn;
		if ( !RemoteControl ) (rcForward, rcTurn, rcJump) = (0, 0, false);
		else { VotvRobots.Release( GameObject ); (fixing, target) = (false, null); }
	}

	[Rpc.Host]
	public void RequestRemoteInput( float forward, float turn, bool jump )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfur>()?.GetMethod( nameof( RequestRemoteInput ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestRemoteInput ), TypeName = typeof( VotvKerfur ).FullName,
				Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostRemoteInput( forward, turn, jump )
			};
			__rpc_Wrapper( in wrapped, forward, turn, jump );
			return;
		}
#endif
		HostRemoteInput( forward, turn, jump );
	}

	void HostRemoteInput( float forward, float turn, bool jump )
	{
		if ( !Networking.IsHost || !IsOn || !RemoteControl ) return;
		rcForward = float.IsFinite( forward ) ? Math.Clamp( forward, -1, 1 ) : 0;
		rcTurn = float.IsFinite( turn ) ? Math.Clamp( turn, -1, 1 ) : 0;
		if ( jump ) rcJump = true;
		sinceRcInput = 0;
	}

	float Pitch => Variant switch { 1 => 1.1f, 2 => 1.2f, _ => 1f };
	void Meow( float pitch ) => VotvAudio.PlayNetworked( $"/Game/audio/effects/kerfur2meow-0{Random.Shared.Next( 1, 4 )}", WorldPosition + Vector3.Up * 100 * Cm, .5f, pitch, 900 );

	void SetOn( bool on )
	{
		IsOn = on;
		if ( on ) Meow( Pitch );
		else VotvAudio.PlayNetworked( "beep", WorldPosition, .6f );
		VotvRobots.Release( GameObject );
		(fixing, backing, target) = (false, 0, null);
		// Active: upright and stiff (angular damping 30, low centre of mass); inactive: free to tip over.
		if ( GetComponent<Rigidbody>() is { } body )
		{
			body.Locking = on ? new PhysicsLock { Pitch = true, Roll = true } : default;
			body.AngularDamping = on ? 30 : 0;
		}
		// Switched on it rolls: the body is a capsule driven by velocity, and a carpet's friction stalled that ramp
		// (it crawled by unstuck hops indoors). Brake() does the stopping. Switched off it sits like any other prop.
		if ( GetComponent<CapsuleCollider>() is { } capsule ) capsule.Friction = on ? 0 : null;
	}

	// ---------------------------------------------------------------- host brain

	VotvServerRack target;
	bool fixing;
	TimeUntil fixDone, nextThink, nextDoors;
	TimeSince stalled;
	/// <summary>Unstuck: seconds left backing up, then waiting before the hop.</summary>
	float backing, pause;
	readonly VotvRobots.Progress progress = new();

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		var dt = Time.Delta;
		var body = GetComponent<Rigidbody>();
		// energy: +dt/5 while charging, -dt/30 while active, both at once when it is on and plugged in.
		if ( Cord?.IsPowered == true ) Battery = MathF.Min( 100, Battery + dt / 5 );
		if ( IsOn && (Battery -= dt / 30) <= 0 ) { Battery = 0; SetOn( false ); }

		if ( !IsOn ) { RemoteControl = false; State = Mode.Off; SyncCamera( false ); return; }
		SyncCamera( true );
		if ( nextDoors <= 0 ) { nextDoors = .5f; VotvRobots.OpenDoors( Scene, WorldPosition, 100 * Cm ); }

		if ( RemoteControl )
		{
			State = Mode.Idle;
			if ( sinceRcInput > .35f ) (rcForward, rcTurn) = (0, 0);
			if ( body.IsValid() )
			{
				if ( MathF.Abs( rcTurn ) > .01f ) WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() - rcTurn * 135 * dt );
				body.AngularVelocity = Vector3.Zero;
				var wish = WorldRotation.Forward * (rcForward * Speed * 1.35f);
				body.Velocity = Vector3.Lerp( body.Velocity.WithZ( 0 ), wish, Math.Min( 1, dt * 6 ) ).WithZ( body.Velocity.z );
				if ( rcJump )
				{
					rcJump = false;
					if ( MathF.Abs( body.Velocity.z ) < 15 )
					{
						body.Velocity += Vector3.Up * 165;
						VotvAudio.PlayNetworked( "/Game/audio/effects/kerfurJump", WorldPosition, .7f, 1, 800 );
					}
				}
			}
			return;
		}

		if ( fixing )
		{
			State = Mode.FixingServer;
			Brake( body, dt );
			if ( fixDone > 0 ) return;
			fixing = false;
			VotvRobots.Release( GameObject );
			if ( target.IsValid() && target.RepairByRobot() )
			{
				VotvRobots.Say( $"Kerfur repaired server {target.Name}!" );
				Meow( Pitch );
			}
			target = null;
			nextThink = 0;
			return;
		}

		if ( nextThink <= 0 )
		{
			nextThink = .5f;
			// Pending servers (claimed by another robot) and ones it gave up on are skipped.
			var rack = VotvServerRack.FindNearestBroken( Scene, WorldPosition, r => VotvRobots.ClaimedByOther( r.GameObject, GameObject ) || progress.Ignored( r.GameObject ) );
			if ( rack != target ) { target = rack; progress.Reset(); }
			if ( target.IsValid() ) VotvRobots.Claim( target.GameObject, GameObject );
			else VotvRobots.Release( GameObject );
		}

		Vector3 goal;
		float accept;
		if ( target.IsValid() ) (goal, accept) = (target.WorldPosition, 75 * Cm);
		else if ( VotvRobots.NearestPlayer( Scene, WorldPosition ) is { } player ) (goal, accept) = (player.WorldPosition, 100 * Cm);
		else { State = Mode.Idle; Brake( body, dt ); return; }

		var distance = WorldPosition.WithZ( 0 ).Distance( goal.WithZ( 0 ) );
		if ( target.IsValid() && progress.GaveUp( target.GameObject, distance, 15 ) ) { target = null; VotvRobots.Release( GameObject ); return; }
		// Close enough, or wedged against the rack's neighbours right beside it.
		var arrived = distance < accept || (target.IsValid() && distance < accept * 2.5f && stalled > 2);
		if ( arrived )
		{
			Brake( body, dt );
			if ( !target.IsValid() ) { State = Mode.Idle; return; }
			// task(): kerfus_Anim for 5 s, then fix().
			(fixing, fixDone) = (true, 5);
			VotvAudio.PlayNetworked( $"/Game/audio/effects/sparkLong-0{Random.Shared.Next( 1, 5 )}", target.WorldPosition + Vector3.Up * 40, .6f, 1, 700 );
			VotvAudio.PlayNetworked( "server_fix", target.WorldPosition, .7f, 1, 600 );
			return;
		}
		State = target.IsValid() ? Mode.SeekingServer : Mode.Idle;
		Drive( body, goal, dt );
	}

	void Brake( Rigidbody body, float dt )
	{
		if ( body.IsValid() ) body.Velocity = Vector3.Lerp( body.Velocity.WithZ( 0 ), Vector3.Zero, Math.Min( 1, dt * 6 ) ).WithZ( body.Velocity.z );
		stalled = 0;
	}

	void Drive( Rigidbody body, Vector3 goal, float dt )
	{
		if ( !body.IsValid() ) return;
		var flat = body.Velocity.WithZ( 0 );
		if ( flat.Length > Speed * .3f ) stalled = 0;

		// Jump/unstuck (VotV checks every second): back up 0.4–0.75 s, wait 0.4–0.75 s, then hop forward.
		if ( backing <= 0 && pause <= 0 && stalled > 1 )
		{
			backing = .4f + .35f * Random.Shared.NextSingle();
			pause = .4f + .35f * Random.Shared.NextSingle();
		}
		if ( backing > 0 || pause > 0 )
		{
			State = Mode.Stuck;
			if ( backing > 0 ) { backing -= dt; body.Velocity = (-WorldRotation.Forward * Speed * .6f).WithZ( body.Velocity.z ); return; }
			pause -= dt;
			body.Velocity = (body.Velocity.WithZ( 0 ) * .9f).WithZ( body.Velocity.z );
			if ( pause > 0 ) return;
			// doorStuck forward*500 + (0,0,2000) on the wheel, with kerfurJump.
			body.Velocity += WorldRotation.Forward * 60 + Vector3.Up * 120;
			VotvAudio.PlayNetworked( "/Game/audio/effects/kerfurJump", WorldPosition, .7f, 1, 800 );
			stalled = 0;
			return;
		}

		var to = (goal - WorldPosition).WithZ( 0 ).Normal;
		var dir = VotvRobots.Avoid( Scene, GameObject, WorldPosition + Vector3.Up * 18, to, 8, 20 );
		var yaw = MathX.Lerp( WorldRotation.Yaw(), WorldRotation.Yaw() + MathX.DeltaDegrees( WorldRotation.Yaw(), Rotation.LookAt( dir ).Yaw() ), Math.Min( 1, dt * 5 ) );
		WorldRotation = Rotation.FromYaw( yaw );
		body.AngularVelocity = Vector3.Zero;
		// It rolls the way it faces, so it turns before it drives off.
		var along = MathF.Max( 0, Vector3.Dot( WorldRotation.Forward, dir ) );
		body.Velocity = Vector3.Lerp( flat, WorldRotation.Forward * Speed * along, Math.Min( 1, dt * 4 ) ).WithZ( body.Velocity.z );
	}

	// ---------------------------------------------------------------- every machine: looks, face, sound

	int shownVariant = -1, shownPets;
	GameObject visual;
	VotvAnimator animator;
	bool armsExtended;
	VotvRobots.FaceScreen face;
	TimeSince sincePetShown = 10;
	SoundHandle roll;
	Vector3 lastPosition;

	protected override void OnUpdate()
	{
		if ( shownVariant != Variant )
		{
			shownVariant = Variant;
			if ( visual.IsValid() ) visual.Destroy();
			face?.Destroy();
			var skin = Skins[Math.Clamp( Variant, 0, Skins.Length - 1 )];
			// p_kerfus faces Unreal +Y; yaw 90 turns it to face +X here. Frame 0 of kerfus_Anim tucks the side arms
			// neatly inside the closed hatches (the raw bind pose sticks them 2 m straight out).
			visual = VotvRobots.AnimatedVisual( GameObject, Mesh, skin, Anim, Rotation.FromYaw( 90 ), out animator, loop: false, rate: 0f );
			armsExtended = false;
			// The head's front (the mesh's face slot) leans back 18°: 20 cm out at z 95, 11 cm at z 122. The screen lies on it.
			face = new VotvRobots.FaceScreen( GameObject, new Vector3( 17.2f, 0, 107 ) * Cm, 26 * Cm, VotvRobots.Tint( Colors[Math.Clamp( Variant, 0, Colors.Length - 1 )] ), -18 );
		}
		if ( animator.IsValid() )
		{
			var wantArms = IsOn && State == Mode.FixingServer;
			if ( wantArms != armsExtended )
			{
				armsExtended = wantArms;
				animator.Loop = false;
				animator.PlaybackRate = wantArms ? 1f : -1.5f;
			}
			face?.FollowBone( animator, "body", new Vector3( 0, 17.2f, 107 ) );
		}
		if ( Pets != shownPets ) { shownPets = Pets; sincePetShown = 0; }
		face?.Show( Expression );

		// The roll loop (corrds_loop, volume 0.1, pitch 0.5..1.5 by wheel speed) while it's on.
		var speed = Time.Delta > 0 ? (WorldPosition - lastPosition).WithZ( 0 ).Length / Time.Delta : 0;
		lastPosition = WorldPosition;
		if ( IsOn && roll is null ) roll = VotvAudio.Loop( "/Game/audio/effects/corrds_loop", WorldPosition, .1f, 600 );
		if ( !IsOn && roll is not null ) { roll.Stop(); roll = null; }
		if ( roll is not null )
		{
			roll.Position = WorldPosition + Vector3.Up * 68 * Cm;
			roll.Pitch = MathX.Lerp( .5f, 1.5f, Math.Clamp( speed / Speed, 0, 1 ) );
			VotvAudio.SetLoopVolume( roll, speed > 2 ? .1f : 0 );
		}
	}

	string Expression
	{
		get
		{
			if ( !IsOn ) return Battery <= 0 ? "x_x" : "";
			if ( sincePetShown < 1.5f ) return "^_^";
			return State switch
			{
				_ when Cord?.IsPowered == true => $"+{Battery:0}%\n[{new string( '#', (int)(Battery / 10) )}{new string( '.', 10 - (int)(Battery / 10) )}]",
				Mode.FixingServer or Mode.Stuck => ">_<",
				Mode.SeekingServer => "o_o",
				_ => ":3",
			};
		}
	}

	protected override void OnDestroy()
	{
		roll?.Stop();
		face?.Destroy();
		if ( Networking.IsHost ) VotvRobots.Release( GameObject );
	}

	// ---------------------------------------------------------------- spawning

	void SyncCamera( bool active )
	{
		var cam = Components.Get<VotvSecurityCamera>( FindMode.EverythingInDescendants );
		if ( cam.IsValid() && cam.Active != active ) cam.Active = active;
	}

	/// <summary>Host: a networked wheeled Kerfur at a ground point, switched on, with its rear plug and CCTV camera. Null if refused.</summary>
	internal static GameObject HostSpawn( Scene scene, Vector3 point, float yaw, int variant )
	{
		if ( !Networking.IsHost || scene.GetAllComponents<VotvKerfur>().Count() >= MaxInScene ) return null;
		using var scope = scene.Push();
		var go = new GameObject( false, "Kerfur" ) { NetworkMode = NetworkMode.Object, WorldPosition = point, WorldRotation = Rotation.FromYaw( yaw ) };
		go.Tags.Add( "votv-npc" );
		var capsule = go.AddComponent<CapsuleCollider>();
		(capsule.Start, capsule.End, capsule.Radius) = (Vector3.Up * 23 * Cm, Vector3.Up * 100 * Cm, 23 * Cm);
		var body = go.AddComponent<Rigidbody>();
		(body.MassOverride, body.LinearDamping) = (40, .2f);
		var meta = go.AddComponent<VotvPropMeta>();
		(meta.DisplayName, meta.ActorName, meta.ActorClass, meta.CanCollect, meta.Weight) = ("Kerfur", "Kerfur", "p_kerfus_C", false, 40);
		var kerfur = go.AddComponent<VotvKerfur>();
		kerfur.Variant = Math.Clamp( variant, 0, Skins.Length - 1 );
		// Built-in prop_camera_good child (spec §1.3: forward head POV, 704x576 @ 24 fps).
		var camGo = new GameObject( go, true, "Kerfur camera" ) { LocalPosition = new Vector3( 28, 0, 102 ) * Cm };
		var cam = camGo.AddComponent<VotvSecurityCamera>();
		(cam.AttachedToRobot, cam.Tier, cam.Active, cam.CamName) = (true, "good", true, $"Kerfur ({Colors[kerfur.Variant]})");
		go.Enabled = true;
		if ( Networking.IsActive ) go.NetworkSpawn();
		kerfur.SetOn( true );
		// p_kerfus ReceiveBeginPlay (7653): progressAdvancement('getKerfur'), idempotent so a reloaded Kerfur is harmless.
		VotvAdvancements.Record( scene, "getKerfur" );
		// The rear cord: (0,-21,11) in p_kerfus (Unreal +Y forward, mesh 18 cm under the root), length 300 cm. It leaves
		// at the 23 cm capsule's surface here, so the reeled-in plug isn't buried in the robot's collision.
		VotvPowerCord.Attach( go, new Vector3( -23, 0, 29 ) * Cm, 300 * Cm, 180 );
		VotvAudio.PlayNetworked( "pickup", point );
		return go;
	}

	[ConCmd( "votv_kerfur_spawn" )]
	public static void SpawnCommand( string color = "blue" ) => VotvRobots.SpawnInFront( false, Math.Max( 0, Array.IndexOf( Colors, color.ToLowerInvariant() ) ) );

	/// <summary>
	/// Asks the host for a robot: <paramref name="fromProp"/> (a store-bought Kerfur box) is unboxed in place, otherwise a
	/// new one goes at <paramref name="point"/>.
	/// </summary>
	[Rpc.Host]
	public static void RequestSpawn( bool omega, int variant, Vector3 point, float yaw, Guid fromProp )
	{
#if VOTV_TRUSTED
		// No RPC source rewriter in the standalone DLL: a static RPC goes through Rpc.OnCallRpc.
		var method = Game.TypeLibrary.GetType<VotvKerfur>()?.GetMethod( nameof( RequestSpawn ) );
		if ( method != null && Networking.IsActive )
		{
			var wrapped = new WrappedMethod
			{
				Object = null, MethodIdentity = method.Identity, MethodName = nameof( RequestSpawn ), TypeName = typeof( VotvKerfur ).FullName,
				Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => VotvRobots.HostSpawnRequest( omega, variant, point, yaw, fromProp )
			};
			Rpc.OnCallRpc( wrapped, omega, variant, point, yaw, fromProp );
			return;
		}
#endif
		VotvRobots.HostSpawnRequest( omega, variant, point, yaw, fromProp );
	}

	/// <summary>A host toast for everyone (only the host's are shown).</summary>
	[Rpc.Broadcast]
	public static void Announce( string text )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKerfur>()?.GetMethod( nameof( Announce ) );
		if ( method != null && Networking.IsActive )
		{
			var wrapped = new WrappedMethod
			{
				Object = null, MethodIdentity = method.Identity, MethodName = nameof( Announce ), TypeName = typeof( VotvKerfur ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute() }, Resume = () => ShowAnnouncement( text )
			};
			Rpc.OnCallRpc( wrapped, text );
			return;
		}
#endif
		ShowAnnouncement( text );
	}

	static void ShowAnnouncement( string text )
	{
		if ( Rpc.Caller is { IsHost: false } || text is not { Length: > 0 and <= 160 } ) return;
		VotvShared.ShowToast( text );
	}
}

/// <summary>Shared pieces of the Kerfur and Kerfur-Omega brains: looks, steering, claims, spawning.</summary>
static class VotvRobots
{
	// ---------------------------------------------------------------- looks

	static readonly Dictionary<string, Model> models = new();

	/// <summary>
	/// A skeletal mesh drawn rigidly in its bind pose (the mount only registers static meshes as .vmdl), cached per
	/// path; a dev box when the pak can't give it.
	/// </summary>
	internal static Model Skeletal( string objectPath )
	{
		if ( models.TryGetValue( objectPath, out var cached ) && cached is { IsError: false } ) return cached;
		Model model = null;
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is VotvMount mount && VotvMount.ToPakPath( objectPath ) is { } pak )
		{
			try
			{
				var pkg = mount.Open( pak );
				model = VotvModel.Build( mount, pkg, SkeletalMeshReader.Read( pkg ), $"votv{objectPath}", pak, mirror: false, collision: false );
			}
			catch ( Exception e ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( e, $"VotV robot: couldn't read {objectPath}" ); }
		}
		if ( model is null || model.IsError ) return null;
		return models[objectPath] = model;
	}

	/// <summary>An animated skeletal body via <see cref="VotvAnimator"/> with slot-0 skin override, falling back to <see cref="Visual"/> if unmounted.</summary>
	internal static GameObject AnimatedVisual( GameObject root, string mesh, string skin, string anim, Rotation rotation,
		out VotvAnimator animator, bool loop = true, float rate = 1f )
	{
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount { Pak: not null } )
		{
			animator = null;
			return Visual( root, mesh, skin, rotation );
		}
		var go = new GameObject( root, true, "Body" ) { NetworkMode = NetworkMode.Never };
		go.LocalRotation = rotation;
		animator = go.AddComponent<VotvAnimator>();
		animator.MeshPath = mesh;
		animator.MaterialOverride = skin;
		animator.AnimPath = anim;
		animator.Loop = loop;
		animator.PlaybackRate = rate;
		animator.Time = 0;
		return go;
	}

	/// <summary>The body: a local-only child (runtime models can't be networked by path) with the skin on slot 0.</summary>
	internal static GameObject Visual( GameObject root, string mesh, string skin, Rotation rotation )
	{
		var go = new GameObject( root, true, "Body" ) { NetworkMode = NetworkMode.Never };
		go.LocalRotation = rotation;
		var renderer = go.AddComponent<ModelRenderer>();
		var model = Skeletal( mesh );
		if ( model is null )
		{
			// No pak: a plain box the robot's size, so it can still be seen and used.
			model = Model.Load( "models/dev/box.vmdl" );
			go.LocalScale = new Vector3( 20, 20, 45 ) / MathF.Max( 1, model.Bounds.Size.x );
			go.LocalPosition = Vector3.Up * 22;
		}
		renderer.Model = model;
		var url = (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.MountUrl( skin, ".vmat" );
		if ( url is not null && Material.Load( url ) is { IsError: false } material ) renderer.Materials.SetOverride( 0, material );
		return go;
	}

	/// <summary>VotV's face tints (blue, red, green, pink); yellow for the p_kerfus_y body.</summary>
	internal static Color Tint( string color ) => color switch
	{
		"pink" => new Color( 1f, .5f, .8f ), "red" => new Color( 1f, .35f, .3f ), "yellow" => new Color( 1f, .85f, .3f ), _ => new Color( .45f, .82f, 1f ),
	};

	/// <summary>A small glowing screen with a text face, parented to the robot's head.</summary>
	internal sealed class FaceScreen
	{
		const string Css = """
			.kf { width: 100%; height: 100%; justify-content: center; align-items: center; background-color: #04070a; border-radius: 40px; }
			.kf .f { font-family: Consolas; font-size: 120px; font-weight: bold; white-space: pre; text-align: center; }
			.kf .f.small { font-size: 56px; }
			""";
		readonly GameObject root;
		readonly Color tint;
		readonly Rotation tilt;
		Label label;

		/// <param name="pitch">Degrees the screen leans (negative: top away from the viewer), for a head whose front isn't upright.</param>
		public FaceScreen( GameObject parent, Vector3 local, float width, Color tint, float pitch = 0 )
		{
			this.tint = tint;
			tilt = Rotation.FromPitch( pitch );
			root = new GameObject( parent, true, "Face screen" ) { NetworkMode = NetworkMode.Never };
			root.LocalPosition = local;
			root.LocalRotation = tilt;
			// A WorldPanel faces its +X, which is the robot's front.
			var surface = root.AddComponent<Sandbox.WorldPanel>();
			surface.InteractionRange = 0;
			surface.PanelSize = new Vector2( 400, 300 );
			root.LocalScale = Vector3.One * (width / (surface.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale));
		}

		public void Show( string text )
		{
			if ( !root.IsValid() ) return;
			if ( label == null && root.GetComponent<Sandbox.WorldPanel>()?.GetPanel() is RootPanel panel )
			{
				panel.StyleSheet.AddInline( Css, "votv-kerfur-face" );
				panel.AddClass( "kf" );
				label = panel.Add.Label( "", "f" );
				label.Style.FontColor = tint;
			}
			if ( label == null ) return;
			label.SetClass( "small", text.Contains( '\n' ) );
			VotvUi.Set( label, text );
		}

		public void FollowBone( VotvAnimator animator, string boneName, Vector3 unrealBindPos )
		{
			if ( !root.IsValid() || !animator.IsValid() ) return;
			if ( animator.TryTransformBindPoint( boneName, unrealBindPos, out var world ) )
			{
				root.WorldPosition = world.Position;
				root.WorldRotation = world.Rotation * tilt;
			}
		}

		public void Destroy()
		{
			if ( root.IsValid() ) root.Destroy();
		}
	}

	// ---------------------------------------------------------------- steering

	static readonly float[] Fan = { 0, 35, -35, 70, -70, 110, -110 };

	/// <summary>The first heading from a fan around <paramref name="dir"/> whose sphere sweep is clear; else back the way it came.</summary>
	internal static Vector3 Avoid( Scene scene, GameObject self, Vector3 from, Vector3 dir, float radius, float look )
	{
		foreach ( var angle in Fan )
		{
			var d = Rotation.FromYaw( angle ) * dir;
			var hit = scene.Trace.Sphere( radius, from, from + d * look ).IgnoreGameObjectHierarchy( self ).WithoutTags( "player" ).Run();
			if ( !hit.Hit ) return d;
		}
		return -dir;
	}

	/// <summary>VotV's doorOpen(false) on doors near a robot: unlocked, unjammed doors hold open for a few seconds.</summary>
	internal static void OpenDoors( Scene scene, Vector3 at, float range )
	{
		foreach ( var door in scene.GetAllComponents<VotvDoor>() )
			if ( door.Unlocked && !door.Jammed && !door.IsOpen && door.WorldPosition.WithZ( 0 ).Distance( at.WithZ( 0 ) ) < range && MathF.Abs( door.WorldPosition.z - at.z ) < 120 )
				door.HostSetUnlocked( true );
	}

	internal static PlayerController NearestPlayer( Scene scene, Vector3 at ) =>
		scene.GetAllComponents<PlayerController>().MinBy( p => p.WorldPosition.DistanceSquared( at ) );

	/// <summary>Gives up on a target that it hasn't got closer to for a while (VotV's serverIgnores), for a minute.</summary>
	internal sealed class Progress
	{
		readonly Dictionary<GameObject, TimeUntil> ignored = new();
		float best = float.MaxValue;
		TimeSince improved;

		public void Reset() => (best, improved) = (float.MaxValue, 0);
		public bool Ignored( GameObject target ) => ignored.TryGetValue( target, out var until ) && until > 0;

		public bool GaveUp( GameObject target, float distance, float seconds )
		{
			if ( distance < best - 20 ) (best, improved) = (distance, 0);
			if ( improved < seconds ) return false;
			ignored[target] = 60;
			Reset();
			return true;
		}
	}

	// ---------------------------------------------------------------- claims (gamemode.kerfusPendingServers)

	static readonly Dictionary<GameObject, GameObject> claims = new();

	internal static void Claim( GameObject target, GameObject robot ) => claims[target] = robot;
	internal static bool ClaimedByOther( GameObject target, GameObject robot ) => claims.TryGetValue( target, out var by ) && by.IsValid() && by != robot;

	internal static void Release( GameObject robot )
	{
		foreach ( var key in claims.Where( c => c.Value == robot || !c.Value.IsValid() ).Select( c => c.Key ).ToList() ) claims.Remove( key );
	}

	// ---------------------------------------------------------------- messages and spawning

	/// <summary>Host: a toast on every machine.</summary>
	internal static void Say( string text )
	{
		if ( Networking.IsActive ) VotvKerfur.Announce( text );
		else VotvShared.ShowToast( text );
	}

	/// <summary>Unboxable store props: list_store kerfus (p_kerfus), kerfus_0 (pink), kerfus_1 (red), kerfus_2 (yellow); kerfurO crafts.</summary>
	internal static (bool Omega, int Variant)? DeployKind( string propId ) => propId switch
	{
		"kerfus" => (false, 0), "kerfus_0" => (false, 1), "kerfus_1" => (false, 2), "kerfus_2" => (false, 3),
		"kerfurO" => (true, 0), "kerfurO_p" => (true, 1), "kerfurO_r" => (true, 2),
		_ => null,
	};

	/// <summary>Puts a new robot on the ground in front of the local player, facing them (the host spawns it).</summary>
	internal static void SpawnInFront( bool omega, int variant )
	{
		var scene = Game.ActiveScene;
		var player = scene?.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );
		if ( !player.IsValid() ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_kerfur: there's no local player." ); return; }
		var eye = player.EyeTransform;
		var forward = eye.Forward.WithZ( 0 );
		forward = forward.Length > .1f ? forward.Normal : player.WorldRotation.Forward.WithZ( 0 ).Normal;
		var ahead = scene.Trace.Ray( eye.Position, eye.Position + forward * 80 ).Radius( 10 ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		var distance = ahead.Hit ? ahead.Distance - 20 : 80;
		if ( distance < 30 ) { VotvShared.ShowToast( "Not enough room for a robot here." ); return; }
		var point = eye.Position + forward * distance;
		var ground = scene.Trace.Ray( point, point + Vector3.Down * 400 ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		if ( ground.Hit ) point = ground.HitPosition + Vector3.Up * 2;
		if ( !Networking.IsHost ) VotvShared.ShowToast( "Asked the host for a robot" );
		VotvKerfur.RequestSpawn( omega, variant, point, eye.Rotation.Yaw() + 180, Guid.Empty );
	}

	/// <summary>Host: unboxes a store-bought robot box the caller is looking at.</summary>
	internal static void Deploy( GameObject box )
	{
		if ( box.IsValid() && DeployKind( box.GetComponent<VotvPropMeta>()?.PropId ) is { } kind )
			VotvKerfur.RequestSpawn( kind.Omega, kind.Variant, box.WorldPosition, box.WorldRotation.Yaw(), box.Id );
	}

	internal static void HostSpawnRequest( bool omega, int variant, Vector3 point, float yaw, Guid fromProp )
	{
		var scene = Game.ActiveScene;
		if ( !Networking.IsHost || scene is null ) return;
		var caller = VotvRpcGuard.Caller( scene );
		if ( !caller.IsValid() || caller.WorldPosition.Distance( point ) > 400 ) return;
		GameObject box = null;
		if ( fromProp != Guid.Empty )
		{
			// The box decides the robot, never the request.
			box = scene.Directory.FindByGuid( fromProp );
			if ( !box.IsValid() || DeployKind( box.GetComponent<VotvPropMeta>()?.PropId ) is not { } kind ) return;
			(omega, variant, point) = (kind.Omega, kind.Variant, box.WorldPosition);
			var ground = scene.Trace.Ray( point + Vector3.Up * 20, point + Vector3.Down * 200 ).IgnoreGameObjectHierarchy( box ).Run();
			if ( ground.Hit ) point = ground.HitPosition + Vector3.Up * 2;
		}
		var go = omega ? VotvKerfurOmega.HostSpawn( scene, point, yaw, variant ) : VotvKerfur.HostSpawn( scene, point, yaw, variant );
		if ( go is not null && box.IsValid() ) box.Destroy();
		if ( !caller.IsProxy )
			VotvShared.ShowToast( go is null ? $"Couldn't spawn a robot (no room, or already {(omega ? VotvKerfurOmega.MaxInScene : VotvKerfur.MaxInScene)})." : $"{(omega ? "Kerfur-Omega" : "Kerfur")} is up and running!" );
	}
}
