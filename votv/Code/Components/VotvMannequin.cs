using System;
using System.Collections.Generic;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvMannequin : Sandbox.Internal.IFixedUpdateSubscriber, Sandbox.Internal.IUpdateSubscriber { }
public sealed partial class VotvMannequinDirector : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>The separate walking prop, mann_w. Its rigidbody stays available to the regular carry system.</summary>
public sealed partial class VotvMannequin : Component
{
	const string RigPath = "/Game/meshes/mann/skel/live/";
	const string Stand = RigPath + "mann_standChill1", Walk = RigPath + "mmann_rigg_Anim";
	const float Cm = UnrealSpace.Scale;
	// The right shoulder is at -X in the cooked pose: UE +Y forward becomes s&box -Y.
	internal const float FacingYaw = 90f;
	const float Range = 20000 * Cm;

#pragma warning disable CS0618
	// Zero is the stand pose. Walk frames are 1–24 and form a repeating one-second cycle.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int PoseFrame { get; set; }
#pragma warning restore CS0618

	Rigidbody body;
	VotvAnimator animator;
	TimeUntil nextLook, sawUntil, nextHop;
	TimeSince walkAge;
	TimeSince age;
	int lastFrame = -1;
	bool inView;
	bool saw;

	internal float Age => age;

	internal static bool IsStandingProp( string cls ) => cls is "prop_mannequin_C" or "prop_mannequin1_C";

	protected override void OnStart()
	{
		age = 0;
		body = GetComponent<Rigidbody>();
		if ( body.IsValid() && body.PhysicsBody.IsValid() )
		{
			body.MassCenterOverride = body.WorldTransform.PointToLocal( body.PhysicsBody.MassCenter ) + Vector3.Down * (25 * Cm);
			body.OverrideMassCenter = true;
		}
		if ( GetComponent<ModelRenderer>() is { } renderer ) renderer.Enabled = false;
		GameObject.Tags.Add( VotvNpcSync.NpcTag );
		var visual = new GameObject( GameObject, true, "Mannequin rig" ) { NetworkMode = NetworkMode.Never, LocalScale = 1.1f };
		animator = visual.AddComponent<VotvAnimator>();
		animator.MeshPath = RigPath + "mmann_rigg";
		animator.AnimPath = Stand;
		animator.BlendDuration = .25f;
	}

	protected override void OnUpdate()
	{
		if ( !animator.IsValid() || PoseFrame == lastFrame ) return;
		var seconds = Math.Max( 0, PoseFrame - 1 ) / 24f;
		if ( lastFrame < 0 || (lastFrame == 0) != (PoseFrame == 0) )
		{
			animator.Play( PoseFrame == 0 ? Stand : Walk, PoseFrame > 0 );
			animator.Time = seconds;
		}
		else
		{
			var difference = MathF.Abs( animator.Time - seconds );
			if ( MathF.Min( difference, 1 - difference ) > .13f ) animator.Time = seconds;
		}
		lastFrame = PoseFrame;
	}

	internal static bool CanDrive( Rigidbody body ) => body.IsValid() && body.MotionEnabled && !body.IsProxy
		&& VotvShared.IsHeldBody?.Invoke( body ) != true;

	internal void BeginCarry()
	{
		if ( !body.IsValid() ) return;
		body.LinearDamping = .01f;
		body.AngularDamping = 0;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( !CanDrive( body ) )
		{
			PoseFrame = 0;
			nextLook = 0;
			return;
		}

		var players = Scene.GetAllComponents<PlayerController>();
		if ( nextLook <= 0 )
		{
			nextLook = .1f;
			inView = Viewers( players ).Any( p => Seen( Scene, p, WorldPosition + Vector3.Up * (90 * Cm), GameObject ) );
			if ( saw && sawUntil <= 0 )
			{
				saw = inView;
				if ( saw ) sawUntil = Game.Random.Float( 10, 20 );
			}
			if ( inView && PoseFrame > 0 && !saw )
			{
				saw = true;
				sawUntil = Game.Random.Float( 10, 20 );
			}
		}
		var looking = inView || saw;
		body.LinearDamping = looking ? .01f : 10f;
		body.AngularDamping = looking ? 0f : 40f;
		if ( looking )
		{
			if ( PoseFrame > 0 ) body.AngularVelocity = Vector3.Zero;
			PoseFrame = 0;
			return;
		}
		if ( PoseFrame == 0 ) walkAge = 0;
		PoseFrame = 1 + (int)((float)walkAge * 24f) % 24;

		var target = Viewers( players ).MinBy( p => p.EyePosition.Distance( WorldPosition ) );
		if ( !target.IsValid() || target.EyePosition.Distance( WorldPosition ) > Range ) return;
		WalkToward( target );
	}

	void WalkToward( PlayerController target )
	{
		var toward = (target.WorldPosition - WorldPosition).WithZ( 0 );
		if ( toward.LengthSquared < 1 ) return;

		var desired = Rotation.LookAt( toward ).Yaw() + FacingYaw;
		var yaw = MathX.DeltaDegrees( WorldRotation.Yaw(), desired ).DegreeToRadian();
		var upright = Vector3.Cross( WorldRotation.Up, Vector3.Up ) * 10f;
		body.AngularVelocity = upright + Vector3.Up * Math.Clamp( yaw * 10f, -16f, 16f );
		body.Sleeping = false;

		const float stop = 50 * Cm;
		if ( toward.Length <= stop ) return;
		var speed = (250 * 8 * Cm) * Math.Clamp( WorldRotation.Up.z, 0, 1 );
		var step = MathF.Min( speed * Time.Delta, toward.Length - stop );
		if ( step < .01f ) return;

		// shortcut: local swept steering on the mounted collision, until the mount has a traversable navigation mesh.
		foreach ( var heading in SteerAngles )
		{
			var direction = Rotation.FromYaw( heading ) * toward.Normal;
			var next = WorldPosition + direction * step;
			var chest = Vector3.Up * 26;
			var obstacle = Scene.Trace.Ray( WorldPosition + chest, next + chest + direction * 8 ).Radius( 6 )
				.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run();
			if ( obstacle.Hit ) continue;
			var ground = Scene.Trace.Ray( next + Vector3.Up * 24, next + Vector3.Down * 24 )
				.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", VotvNpcSync.NpcTag ).Run();
			if ( !ground.Hit || ground.Normal.z < .55f ) continue;
			var z = body.Velocity.z;
			if ( ground.HitPosition.z - WorldPosition.z > 5 && nextHop <= 0 )
			{
				nextHop = 1;
				z += 400 * Cm;
			}
			if ( z != body.Velocity.z ) body.Velocity = body.Velocity.WithZ( z );
			WorldPosition = next;
			return;
		}
	}

	static readonly float[] SteerAngles = { 0, 35, -35, 70, -70 };

	internal static IEnumerable<PlayerController> Viewers( IEnumerable<PlayerController> players )
		=> players.Where( p => p.IsValid() && p.Active );

	internal static bool Seen( Scene scene, PlayerController player, Vector3 point, GameObject subject )
	{
		var from = player.EyePosition;
		var direction = point - from;
		// Approximate WasRecentlyRendered plus a frustum test for each peer from its replicated eye transform.
		if ( direction.Length > Range || Vector3.Dot( direction.Normal, player.EyeTransform.Forward ) < .65f ) return false;
		var hit = scene.Trace.Ray( from, point ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "player" ).Run();
		return !hit.Hit || hit.GameObject == subject;
	}
}

/// <summary>Runs ticker_mannequinSpawner and mannequinTp from the placed markers, on the host.</summary>
public sealed partial class VotvMannequinDirector : Component
{
	const float Cm = UnrealSpace.Scale;
	TimeUntil nextTicker, nextTeleport;
	float destructionChance = .01f;
	GameObject[] markers;
	GameObject teleportDestination;
	HashSet<Guid> registered;

	protected override void OnStart()
	{
		if ( !Networking.IsHost ) return;
		var placed = Scene.GetAllObjects( true );
		markers = placed.Where( go => go.Tags.Has( "wmannequinspawn_c" ) ).ToArray();
		teleportDestination = placed.FirstOrDefault( go => go.Tags.Has( "mannequintp_c" ) );
		nextTicker = 5460;
		nextTeleport = 600;
		registered = StandingProps().Select( go => go.Id ).ToHashSet();
	}

	IEnumerable<GameObject> StandingProps() => Scene.GetAllComponents<VotvPropMeta>()
		.Where( meta => meta.IsValid() && meta.Active && VotvMannequin.IsStandingProp( meta.ActorClass ) ).Select( meta => meta.GameObject );

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost || markers is not { Length: > 0 } || (nextTicker > 0 && nextTeleport > 0) ) return;
		var clock = VotvDayNight.Find( Scene );
		if ( !clock.IsValid() ) return;
		if ( nextTicker <= 0 ) TickSpawner( clock.DayNumber );
		if ( teleportDestination.IsValid() && nextTeleport <= 0 ) TickTeleport( (int)(clock.TimeOfDay * 24) );
		else if ( !teleportDestination.IsValid() ) nextTeleport = float.MaxValue;
	}

	void TickSpawner( int day )
	{
		var props = StandingProps().ToArray();
		var ids = props.Select( go => go.Id ).ToHashSet();
		destructionChance = MathF.Min( 1f, destructionChance + .1f * registered.Count( id => !ids.Contains( id ) ) );
		registered = ids;
		if ( day < 14 ) { nextTicker = Game.Random.Float( 3600, 4200 ); return; }

		if ( props.Length == 0 )
		{
			nextTicker = Game.Random.Float( 6300, 10800 );
			TrySpawn();
			destructionChance = .01f;
			return;
		}

		nextTicker = Game.Random.Float( 5400, 6300 );
		if ( Game.Random.Float( 0, 1 ) >= destructionChance ) return;
		var original = props[Game.Random.Int( 0, props.Length - 1 )];
		if ( InUse( original ) ) return;
		var stand = VotvPropCatalog.Build( "mann_b", original.WorldTransform, awake: true );
		if ( !stand.IsValid() ) return;
		if ( Networking.IsActive ) stand.NetworkSpawn();
		var sync = GetComponent<VotvWorldSync>();
		if ( original.Tags.Has( VotvMap.PlacementTag ) && sync.IsValid() ) sync.SetHidden( original.Id, true );
		else original.Destroy();
		SpawnHidden();
	}

	internal bool TrySpawn()
	{
		if ( !Networking.IsHost || markers is not { Length: > 0 } ) return false;
		var walkers = Scene.GetAllComponents<VotvMannequin>().ToArray();
		if ( walkers.Length > 4 )
		{
			var oldest = walkers.MaxBy( walker => walker.Age ).GameObject;
			if ( InUse( oldest ) ) return false;
			oldest.Destroy();
			return false;
		}
		return SpawnHidden();
	}

	bool SpawnHidden()
	{
		var viewers = VotvMannequin.Viewers( Scene.GetAllComponents<PlayerController>() ).ToArray();
		if ( viewers.Length == 0 ) return false;
		foreach ( var marker in markers.OrderBy( _ => Game.Random.Float( 0, 1 ) ) )
		{
			if ( !marker.IsValid() || viewers.Any( p => VotvMannequin.Seen( Scene, p, marker.WorldPosition + Vector3.Up * (90 * Cm), marker ) ) ) continue;
			var walker = VotvPropCatalog.Build( "mann_w", marker.WorldTransform, awake: true );
			if ( !walker.IsValid() ) return false;
			if ( Networking.IsActive ) walker.NetworkSpawn();
			return true;
		}
		return false;
	}

	void TickTeleport( int hour )
	{
		nextTeleport = 600;
		if ( hour is > 6 and < 18 || Game.Random.Float( 0, 1 ) >= .05f ) return;
		nextTeleport = Game.Random.Float( 3000, 4200 );
		var players = VotvMannequin.Viewers( Scene.GetAllComponents<PlayerController>() ).ToArray();
		var props = StandingProps().ToArray();
		if ( players.Length == 0 || props.Any( go => InUse( go ) || players.Any( p =>
			p.EyePosition.Distance( go.WorldPosition ) < 1000 * Cm
			|| VotvMannequin.Seen( Scene, p, go.WorldPosition + Vector3.Up * (90 * Cm), go ) ) ) ) return;
		foreach ( var go in props )
		{
			VotvAudio.PlayNetworked( "/Game/audio/effects/bs_r", go.WorldPosition, 1, 1, 2000 );
			go.WorldPosition = teleportDestination.WorldPosition + new Vector3( Game.Random.Float( -100, 100 ),
				Game.Random.Float( -100, 100 ), Game.Random.Float( -200, 200 ) ) * Cm;
			go.WorldRotation = Rotation.Identity;
			go.Transform.ClearInterpolation();
			if ( go.GetComponent<Rigidbody>() is { } body ) body.Sleeping = false;
		}
		teleportDestination.Destroy();
	}

	static bool InUse( GameObject go ) => go.GetComponent<Rigidbody>() is { } body
		&& (body.IsProxy || VotvShared.IsHeldBody?.Invoke( body ) == true);
}
