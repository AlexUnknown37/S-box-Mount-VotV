using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvGarbagePile : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// A VotV trash pile. VotV swaps actors: a settled actorChipPile_C (a Mobility Static mound with the garbageCollider
/// dome) becomes a prop_garbageClump_C when grabbed (the shovel's dirtball wearing the pile's material, at 1.5x), and the
/// clump becomes a pile again where it lands on a floor (ExecuteUbergraph_prop_garbageClump @2874..3573). Here one
/// networked prop swaps between the two looks: the mound is kinematic and never moves on its own (no player bumps, no
/// depenetration from overlapping neighbours); it only thaws into a dynamic ball when the host is asked
/// (<see cref="RequestThaw"/>: grab, events) or the movable prop it rests on moves (docs/audit-food-trash-gaps.md §3.3).
/// </summary>
[Title( "VotV Garbage Pile" ), Category( "Voices of the Void" ), Icon( "delete" )]
public sealed partial class VotvGarbagePile : Component
{
	internal const string BallMesh = "/Game/meshes/shovel/dirtball";
	/// <summary>actorChipPile's walkable collider: one convex dome, 66 cm wide, sunk 15 cm into the floor.</summary>
	internal const string ColliderMesh = "/Game/meshes/chipsPile/garbageCollider";
	const float SettleSpeed = 12, SettleTime = .45f, SlopeSettleTime = 1.5f, BallScale = 1.5f, FloorSlope = .65f, SteepSlope = .5f;

	[Property] public string MoundModel { get; set; }
	[Property] public string BallModel { get; set; }
	/// <summary>The mound's material, worn by the ball (prop_garbageClump.setTex).</summary>
	[Property] public string MaterialOverride { get; set; }
	[Property] public string PileType { get; set; }
	/// <summary>The mound's scale (spawner and init scales); the ball is always <see cref="BallScale"/>.</summary>
	[Property] public Vector3 MoundScale { get; set; } = Vector3.One;
	/// <summary>Velocity a ball spawned by an event starts with (host, first start only).</summary>
	[Property] public Vector3 LaunchVelocity { get; set; }
#pragma warning disable CS0618 // Standalone mount DLL has no generated sync setter.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool IsBall { get; set; }
#pragma warning restore CS0618

	ModelRenderer renderer;
	ModelCollider dome;
	SphereCollider ball;
	Rigidbody body;
	bool? shown;
	Vector3 lastPosition;
	TimeSince slow;
	/// <summary>The movable prop this mound settled on (null on the world), and where it was then.</summary>
	Rigidbody support;
	Vector3 supportAt;

	protected override void OnStart()
	{
		renderer = GetComponentInChildren<ModelRenderer>( true );
		dome = GetComponentInChildren<ModelCollider>( true );
		ball = GetComponent<SphereCollider>( true );
		body = GetComponent<Rigidbody>( true );
		lastPosition = WorldPosition;
		VotvShared.ThawPile = go => go?.GetComponentInParent<VotvGarbagePile>()?.RequestThaw();
		Apply();
		if ( IsBall && !IsProxy && body.IsValid() && LaunchVelocity != Vector3.Zero )
		{
			body.Velocity = LaunchVelocity;
			body.Sleeping = false;
		}
	}

	protected override void OnUpdate()
	{
		if ( shown != IsBall ) Apply();
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( shown != IsBall ) Apply();
		// Observed speed, not only the body's: a client carrying it owns the simulation and the host only sees it move.
		var speed = (WorldPosition - lastPosition).Length / MathF.Max( Time.Delta, .001f );
		lastPosition = WorldPosition;

		if ( !IsBall )
		{
			// A kinematic mound can't move by itself: it only falls when what it rests on goes away or moves.
			if ( support is not null && (!support.IsValid() || !support.GameObject.Active || support.WorldPosition.Distance( supportAt ) > 1f || support.Velocity.Length > 5f) )
				Thaw();
			return;
		}

		var bodySpeed = body.IsValid() && !body.IsProxy ? body.Velocity.Length : 0f;
		// Never settle back into a static pile while a player is holding/carrying the physics ball.
		if ( (body.IsValid() && VotvShared.IsHeldBody?.Invoke( body ) == true)
			|| MathF.Max( speed, bodySpeed ) > SettleSpeed || !Floor( Radius + 4, out var hit ) )
		{
			slow = 0;
			return;
		}
		// VotV's clump settles on floors (@slope .75); a slow ball on a hillside settles too rather than creep downhill forever.
		if ( slow > (hit.Normal.z > FloorSlope ? SettleTime : SlopeSettleTime) )
		{
			IsBall = false;
			Apply();
			VotvAudio.PlayNetworked( "garbage_drop", WorldPosition );
		}
	}

	float Radius => ball.IsValid() ? ball.Radius : 8;

	bool Floor( float reach, out SceneTraceResult hit )
	{
		hit = Scene.Trace.Ray( WorldPosition + Vector3.Up * 2, WorldPosition + Vector3.Down * reach ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "water" ).Run();
		return hit.Hit && hit.Normal.z > SteepSlope;
	}

	/// <summary>Host: turns the mound into a dynamic ball (grabbed, or its support moved).</summary>
	internal void Thaw()
	{
		if ( IsBall ) return;
		IsBall = true;
		Apply();
		if ( body.IsValid() ) body.Sleeping = false;
	}

	/// <summary>Asks the host to thaw this pile (a player is about to grab it).</summary>
	[Rpc.Host]
	public void RequestThaw()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvGarbagePile>()?.GetMethod( nameof( RequestThaw ) );
		if ( method == null ) { if ( Networking.IsHost ) HostThaw(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestThaw ), TypeName = typeof( VotvGarbagePile ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostThaw
		};
		__rpc_Wrapper( in wrapped );
#else
		HostThaw();
#endif
	}

	void HostThaw()
	{
		if ( Networking.IsHost && VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) Thaw();
	}

	/// <summary>Shows the mound or the ball; where this machine simulates it, puts it where that shape rests.</summary>
	void Apply()
	{
		var first = shown is null;
		var asBall = IsBall;
		shown = asBall;
		var model = Load( asBall ? BallModel : MoundModel );
		var scale = asBall ? Vector3.One * BallScale : MoundScale;
		if ( renderer.IsValid() && model is not null )
		{
			renderer.Model = model;
			renderer.MaterialOverride = asBall && !string.IsNullOrEmpty( MaterialOverride ) && Material.Load( MaterialOverride ) is { IsError: false } m ? m : null;
			renderer.GameObject.LocalScale = scale;
		}
		if ( asBall && model is not null && ball.IsValid() ) ball.Radius = MathF.Max( 2, model.Bounds.Size.x * scale.x * .45f );
		if ( dome.IsValid() ) dome.Enabled = !asBall;
		if ( ball.IsValid() ) ball.Enabled = asBall;
		if ( body.IsValid() )
		{
			// A ball damps quickly so it stops on gentle slopes instead of rolling away.
			(body.LinearDamping, body.AngularDamping) = asBall ? (.5f, 2f) : (0f, 0f);
			if ( !asBall && !body.IsProxy ) (body.Velocity, body.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
			body.MotionEnabled = asBall;
		}
		// Keep settled mounds tagged "world" so Sandbox's C inspect overlay skips all 871 piles instead of tanking FPS.
		if ( asBall ) GameObject.Tags.Remove( "world" );
		else GameObject.Tags.Add( "world" );
		lastPosition = WorldPosition;
		if ( first || IsProxy || !body.IsValid() ) return;

		if ( asBall )
		{
			// Lifted off the floor so the ball doesn't start half sunk where the mound's pivot was.
			support = null;
			if ( Floor( 3, out _ ) ) WorldPosition += Vector3.Up * Radius;
			lastPosition = WorldPosition;
			return;
		}
		// Upright, its pivot on the floor beneath it, resting on whatever movable prop is there.
		support = null;
		if ( Floor( Radius + 12, out var hit ) )
		{
			WorldPosition = hit.HitPosition;
			support = hit.GameObject?.GetComponentInParent<Rigidbody>();
			if ( support.IsValid() ) supportAt = support.WorldPosition;
			else support = null;
		}
		WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
		Transform.ClearInterpolation();
		lastPosition = WorldPosition;
	}

	/// <summary>Host: a loose dirt clump (prop_dirtball, a garbage clump of chipType 9) where a shovel dug plain ground.</summary>
	internal static void SpawnDirt( Vector3 at )
	{
		// shortcut: VotV keeps the dirtball on the shovel until thrown (useShovel / throwShovelItem); ours drops at the hole, upgrade when the shovel can hold an item.
		if ( !Networking.IsHost || Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount mount ) return;
		const int dirt = 9;
		var transform = new Transform( at + Vector3.Up * 6, Rotation.FromYaw( Game.Random.Float( 0, 360 ) ), new Vector3( 1.25f, 1.25f, 1.05f ) );
		var pile = Create( null, "Dirt clump (shovel)", transform, mount.MountUrl( Unreal.ActorRules.ChipPileMesh( dirt ), ".vmdl" ), mount.MountUrl( BallMesh, ".vmdl" ),
			mount.MountUrl( ColliderMesh, ".vmdl" ), null, Unreal.ActorRules.ChipPileName( dirt ), "shovel", asBall: true );
		if ( pile is null ) return;
		pile.LaunchVelocity = Vector3.Up * 60;
		if ( Networking.IsActive ) pile.GameObject.NetworkSpawn();
	}

	static Model Load( string url ) => string.IsNullOrEmpty( url ) ? null : Model.Load( url ) is { IsError: false } m ? m : null;

	/// <summary>
	/// A pile object (not yet network-spawned): mound visual with VotV's garbageCollider dome (scaled with it), a disabled
	/// ball sphere, a kinematic body and its <see cref="VotvPropMeta"/>. Null if the mound model doesn't load.
	/// </summary>
	internal static VotvGarbagePile Create( GameObject parent, string name, Transform transform, string moundUrl, string ballUrl, string colliderUrl,
		string material, string pileName, string owner, bool asBall = false )
	{
		if ( Load( moundUrl ) is not { } model ) return null;
		var go = new GameObject( parent, false, name ) { WorldPosition = transform.Position, WorldRotation = transform.Rotation };
		go.NetworkMode = NetworkMode.Object;
		var visual = new GameObject( go, true, "Visual" ) { LocalScale = transform.Scale };
		visual.AddComponent<ModelRenderer>().Model = model;
		if ( Load( colliderUrl ) is { } collider ) visual.AddComponent<ModelCollider>().Model = collider;
		go.AddComponent<SphereCollider>().Enabled = false;
		var body = go.AddComponent<Rigidbody>();
		// shortcut: a mound never simulates (actorChipPile is Mobility Static); without the collider mesh it has no collision.
		(body.MotionEnabled, body.MassOverride) = (asBall, 10);
		var meta = go.AddComponent<VotvPropMeta>();
		// Trash piles are physically grabbed & tossed as a physics ball (prop_garbageClump), never pocketed into the hotbar.
		(meta.ActorName, meta.ActorClass, meta.DisplayName, meta.Kind, meta.CanCollect, meta.Weight, meta.ModelPath) =
			(owner, "actorChipPile_C", $"Trash pile ({pileName})", VotvItemKind.GarbagePile, false, 10, ballUrl);
		var pile = go.AddComponent<VotvGarbagePile>();
		(pile.MoundModel, pile.BallModel, pile.MaterialOverride, pile.PileType, pile.MoundScale, pile.IsBall) = (moundUrl, ballUrl, material, pileName, transform.Scale, asBall);
		go.Enabled = true;
		return pile;
	}
}
