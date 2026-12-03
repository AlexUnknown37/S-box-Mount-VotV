using System;
using System.Collections.Generic;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvBreakable : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A VotV prop with a list_breakableProps row (supply crates, crates, cubicles, barrels, chairs, mannequins, rocks...).
/// Tool hits (<see cref="VotvShared.DamageProp"/>) and hard impacts take its health; at zero the host hides it for
/// everyone and spawns its real gibs and, for a container, every item it held.
/// </summary>
/// <remarks>
/// comp_physicsImpact turns a physics contact into damage using its impulse, body mass and velocity.
/// </remarks>
[Title( "VotV Breakable" ), Category( "Voices of the Void" ), Icon( "broken_image" )]
public sealed partial class VotvBreakable : Component, Component.ICollisionListener
{
	/// <summary>list_breakableProps row, e.g. "wbox", "cubicle".</summary>
	[Property] public string PropId { get; set; }
	[Property] public float Health { get; set; } = 100;
	/// <summary>Divisor for the prop's own impact strength.</summary>
	[Property] public float ImpactResistance { get; set; } = 100;
	[Property] public float DamageResistance { get; set; } = 1;
	/// <summary>Breaking knocks it loose as a physics body (planks, vents, the basement secret wall) instead of hiding it.</summary>
	[Property] public bool Detach { get; set; }
	/// <summary>The tool that opens it in one go: a crowbar pries planks off, a wrench unscrews vents.</summary>
	[Property] public VotvItemKind OpensWith { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Damage { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Broken { get; set; }
#pragma warning restore CS0618

	/// <summary>Most items a broken container throws out (potato x100 is a real roll).</summary>
	const int MaxLoot = 40;

	bool _hidden;
	TimeSince _lastHit = 1;
	/// <summary>Host: where the breaking hit landed, so a detached piece falls away from it.</summary>
	Vector3 _breakAt;

	protected override void OnStart()
	{
		VotvShared.DamageProp ??= Apply;
		VotvPropCatalog.Register();
	}

	/// <summary>Finds the breakable on <paramref name="target"/> or a parent and damages it (host-authoritative).</summary>
	public static bool Apply( GameObject target, float damage, Vector3 at )
	{
		var breakable = target?.Components.Get<VotvBreakable>( FindMode.EverythingInSelfAndAncestors );
		if ( breakable is null || breakable.Broken ) return false;
		// On the host (often inside a client's RPC) go straight to the body: re-entering the [Rpc.Host] wrapper would
		// make Rpc.Caller the host, so the reach check would measure the host's player instead of the swinger.
		if ( Networking.IsHost ) breakable.HostRequest( damage, at );
		else breakable.RequestDamage( damage, at );
		return true;
	}

	protected override void OnUpdate()
	{
		if ( !Broken || _hidden ) return;
		_hidden = true;
		if ( Detach ) { Loosen(); return; }
		// Every machine hides it from the synced flag, so late joiners see it broken too.
		foreach ( var renderer in Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) ) renderer.Enabled = false;
		foreach ( var collider in Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ) ) collider.Enabled = false;
		if ( GetComponent<Rigidbody>() is { } body ) body.Enabled = false;
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
		=> ProcessImpact( collision, this, ref _lastHit );

	internal static void ProcessImpact( Collision collision, VotvBreakable owner, ref TimeSince lastHit )
	{
		if ( !Networking.IsHost || lastHit < 0.1f || owner is { Broken: true } or { Detach: true } ) return;
		var body = collision.Self.Body;
		var other = collision.Other.GameObject;
		var impulse = MathF.Abs( collision.Contact.Impulse ) / UnrealSpace.Scale;
		if ( !(impulse > 10) || !body.IsValid() || body.BodyType != PhysicsBodyType.Dynamic
			|| !(body.Mass > 0) || !other.IsValid() ) return;
		// UE movement sweeps have zero NormalImpulse, even when CharacterMovement pushes the prop afterward.
		if ( other.GetComponentInParent<PlayerController>() is { } player
			&& (collision.Other.Body == player.Body?.PhysicsBody || collision.Other.Collider == player.BodyCollider
				|| collision.Other.Collider == player.FeetCollider) ) return;

		var source = owner?.GameObject ?? body.GameObject;
		var otherBody = collision.Other.Body;
		var radius = source.IsValid() ? VotvModel.RoundedImpactRadius( VotvInventory.ModelOf( source ) ) : 0;
		var strength = ImpactStrength( impulse / body.Mass, body.Velocity, body.AngularVelocity,
			otherBody?.Velocity ?? Vector3.Zero, otherBody?.AngularVelocity ?? Vector3.Zero, collision.Contact.Normal, radius );
		var scaled = strength * 0.05f;
		var squared = scaled * scaled;
		if ( !(squared * squared * 20 >= 40) ) return;
		lastHit = 0;

		var id = owner?.PropId ?? source?.GetComponent<VotvPropMeta>()?.PropId;
		var row = VotvPropCatalog.Catalog?.Breakables.GetValueOrDefault( id ?? "" );
		var resistance = owner?.ImpactResistance ?? row?.ImpactResistance ?? 100;
		var damage = resistance > 0 ? strength / resistance : 0;
		if ( damage < 1 ) return;
		var point = collision.Contact.Point;
		owner?.HostDamage( damage, point );

		// The source's own resistance gate also guards the separate strike against the other actor.
		var outgoing = strength * (row?.Damage ?? 0.002f);
		if ( outgoing >= 1 && other.GetComponentInParent<VotvBreakable>() is { Detach: false } target && target != owner )
			target.HostDamage( outgoing, point );
	}

	static float ImpactStrength( float impulsePerMass, Vector3 linear, Vector3 angular,
		Vector3 otherLinear, Vector3 otherAngular, Vector3 normal, float radius )
	{
		linear /= UnrealSpace.Scale;
		angular *= 180f / MathF.PI;
		var deltaLinear = linear.LengthSquared >= 225 ? MathF.Abs( linear.Length - otherLinear.Length / UnrealSpace.Scale ) : 0;
		var deltaAngular = angular.LengthSquared >= 225 ? MathF.Abs( angular.Length - otherAngular.Length * (180f / MathF.PI) ) : 0;
		var multiplier = Math.Clamp( MathF.Sqrt( deltaLinear * deltaLinear + deltaAngular * deltaAngular ) * 0.002f, 0, 1 );

		if ( radius > 0 )
		{
			var horizontal = linear.WithZ( 0 );
			if ( horizontal.LengthSquared == 0 || angular.LengthSquared == 0 ) return 0;
			var along = normal.Cross( horizontal.Normal.Cross( normal ) ) * deltaLinear;
			var axis = linear.Normal;
			var spinAxis = angular.Normal;
			var spin = spinAxis.Cross( axis.Cross( spinAxis ) )
				* (0.02f * radius * deltaAngular);
			var max = MathF.Max( along.Length, spin.Length );
			var ratio = max > 0 ? (along - spin).Length / max : 0;
			multiplier = Math.Clamp( multiplier * MathF.Pow( ratio, 2.5f ), 0, 1 );
		}

		return impulsePerMass * multiplier;
	}

	[Rpc.Host]
	public void RequestDamage( float damage, Vector3 at )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvBreakable>()?.GetMethod( nameof( RequestDamage ) );
		if ( method == null ) { if ( Networking.IsHost ) HostRequest( damage, at ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestDamage ), TypeName = typeof( VotvBreakable ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostRequest( damage, at )
		};
		__rpc_Wrapper( in wrapped, damage, at );
#else
		HostRequest( damage, at );
#endif
	}

	void HostRequest( float damage, Vector3 at )
	{
		// Tools reach about 120 in; a remote caller must stand near what they hit
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		HostDamage( Math.Clamp( damage, 0, 1000 ), at );
	}

	void HostDamage( float damage, Vector3 at )
	{
		if ( Broken || !(DamageResistance > 0) ) return;
		var applied = damage / DamageResistance;
		if ( !(applied > 1) ) return;
		Damage += applied;
		if ( Damage < Health )
		{
			VotvAudio.PlayNetworked( HitSound( PropId ), at, 0.6f, Random.Shared.Float( 0.9f, 1.1f ) );
			return;
		}
		Broken = true;
		_breakAt = at;
		VotvAudio.PlayNetworked( BreakSound( PropId ), WorldPosition, 1f, Random.Shared.Float( 0.9f, 1.1f ) );
		// prop_asologoPiece: towerStrain as its constraints let go, then concrete_break off the wall.
		if ( Detach && Is( PropId, Concrete ) ) VotvAudio.PlayNetworked( $"/Game/audio/effects/towerStrain-0{Random.Shared.Next( 1, 7 )}", WorldPosition, .8f );
		if ( !Detach ) SpawnPieces();
	}

	/// <summary>
	/// Every machine turns the pinned piece into a loose body (the host simulates it, clients follow its transform):
	/// a plank swings off, a vent grate drops out, the secret wall slab topples away from the hit.
	/// </summary>
	void Loosen()
	{
		var bounds = Components.Get<ModelRenderer>( FindMode.EverythingInSelfAndDescendants )?.Bounds ?? BBox.FromPositionAndSize( WorldPosition, 8 );
		var size = bounds.Size / UnrealSpace.Scale;
		var kg = Math.Clamp( MathF.Pow( size.x * size.y * size.z * 0.75f * 0.001f, 0.75f ), 0.5f, VotvModel.MaxPropMass );
		var body = VotvInventory.MakeDynamic( GameObject, kg );
		VotvPhysicsAudio.Attach( body );
		if ( !Networking.IsHost || body.IsProxy ) return;
		var away = (_breakAt == default ? -WorldRotation.Forward : (_breakAt - bounds.Center).WithZ( 0 )).Normal;
		body.Sleeping = false;
		body.Velocity = away * 60 + Vector3.Down * 10;
		body.AngularVelocity = Vector3.Random * 2;
	}

	/// <summary>Gives <paramref name="go"/> a networked breakable (map build time, so every machine has the same one).</summary>
	static VotvBreakable Add( GameObject go )
	{
		if ( go.GetComponent<VotvBreakable>() is { } existing ) return existing;
		if ( go.NetworkMode != NetworkMode.Object )
		{
			go.NetworkMode = NetworkMode.Object;
			go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		}
		return go.AddComponent<VotvBreakable>();
	}

	static float Row( string id, float fallback ) => VotvPropCatalog.Catalog?.Breakables.GetValueOrDefault( id )?.Health ?? fallback;

	/// <summary>
	/// Pinned pieces that come off instead of shattering: the basement secret wall and ASO logo pieces
	/// (prop_asologoPiece: health 100, then off the wall), pryable and locker planks (pried with prop_pryablePlank's
	/// pryingCrowbar; list_breakableProps "plank") and screwed-on vents (prop_vent runTrigger; "vent_b"). Only tools
	/// break them: impacts don't count while they're pinned. Null for any other class.
	/// </summary>
	public static VotvBreakable Pinned( GameObject go, string cls, string propId )
	{
		var (health, tool) = cls switch
		{
			"prop_basementSecretWall_C" or "prop_asologoPiece_C" => (100f, VotvItemKind.Generic),
			"prop_pryablePlank_C" or "prop_pryablePlank_edgesOnly_C" or "prop_plankLockLocker_C" => (Row( "plank", 80 ), VotvItemKind.Crowbar),
			"prop_vent_C" => (Row( "vent_b", 100 ), VotvItemKind.Wrench),
			_ => (0f, VotvItemKind.Generic)
		};
		if ( health <= 0 ) return null;
		var breakable = Add( go );
		(breakable.PropId, breakable.Health, breakable.ImpactResistance, breakable.DamageResistance, breakable.Detach, breakable.OpensWith) =
			(string.IsNullOrEmpty( propId ) ? cls : propId, MathF.Max( health, 1 ), 100000, 1, true, tool);
		return breakable;
	}

	/// <summary>
	/// customWall_C (the concrete behind the basement secret wall): setHealth = 100 for a cube · ln(bricks·5 + 10)/2 ·
	/// the material's multiplier; it is destroyed outright when that runs out.
	/// shortcut: lib.customWall_getBricks / customWall_material aren't decoded; bricks ≈ scale volume · 8, multiplier 1.
	/// </summary>
	public static VotvBreakable Wall( GameObject go, Vector3 scale )
	{
		var bricks = MathF.Ceiling( MathF.Abs( scale.x * scale.y * scale.z ) * 8 );
		var breakable = Add( go );
		(breakable.PropId, breakable.Health, breakable.ImpactResistance) = ("customWall", 100 * MathF.Log( bricks * 5 + 10 ) / 2, 100000);
		return breakable;
	}

	/// <summary>Host: the row's gibs at their relative transforms, then a container's contents bursting out.</summary>
	void SpawnPieces()
	{
		var body = GetComponent<Rigidbody>();
		var velocity = body.IsValid() ? body.Velocity : Vector3.Zero;
		if ( VotvPropCatalog.Catalog?.Breakables.GetValueOrDefault( PropId ?? "" ) is { } row )
			foreach ( var (gib, relative) in row.Gibs )
			{
				var t = WorldTransform.ToWorld( VotvMap.ToTransform( relative ) );
				VotvPropCatalog.Spawn( gib, t.Position, t.Rotation, velocity + Vector3.Random * 20 );
			}

		if ( GetComponent<VotvPropMeta>() is not { } meta ) return;
		var center = Components.Get<ModelRenderer>( FindMode.EverythingInSelfAndDescendants )?.Bounds.Center ?? WorldPosition;
		var spawned = 0;
		foreach ( var entry in meta.ContainerItems )
		{
			var (id, count) = VotvCatalog.ParseItem( entry );
			for ( var i = 0; i < count && spawned < MaxLoot; i++, spawned++ )
				VotvPropCatalog.Spawn( id, center + Vector3.Random * 8, Rotation.Random, velocity + Vector3.Up * 120 + Vector3.Random.WithZ( 0 ) * 80 );
		}
		meta.ContainerItems.Clear();
	}

	static readonly string[] Metal = { "barrel", "gascan", "drive", "fireext", "rad_b", "fueltank", "rifle", "securitytv", "microwave", "padlock", "roadbarrier", "vent" };
	static readonly string[] Concrete = { "basementSW", "asologo", "customWall" };
	static readonly string[] Glass = { "beer", "wine", "bottle", "vase", "molotov", "pot" };
	static readonly string[] Paper = { "paper", "clipboard", "cardbbox", "cbox_", "orderbox", "toiletroll" };

	static bool Is( string id, string[] words ) => id is not null && Array.Exists( words, w => id.Contains( w, StringComparison.OrdinalIgnoreCase ) );

	static string HitSound( string id ) =>
		Is( id, Concrete ) ? "/Game/audio/effects/physics/impact/concrete_damage_" + Random.Shared.Next( 1, 5 )
		: Is( id, Metal ) ? "/Game/audio/effects/physics/impact/impact_metal_000" + Random.Shared.Next( 1, 4 ) : "/Game/audio/effects/physics/break/break_wood_" + Random.Shared.Next( 1, 5 );

	static string BreakSound( string id ) =>
		Is( id, Concrete ) ? "/Game/audio/effects/concrete_break" + Random.Shared.Next( 1, 3 )
		// prop_vent's own Audio: metal_heavy_impact_Cue as the grate comes loose.
		: Is( id, new[] { "vent" } ) ? "/Game/audio/effects/physics/impact/metal_heavy_impact_" + Random.Shared.Next( 0, 3 )
		: Is( id, Metal ) ? "/Game/audio/effects/physics/break/break_metal_" + Random.Shared.Next( 1, 3 )
		: Is( id, Glass ) ? "/Game/audio/effects/physics/break/break_glass_" + Random.Shared.Next( 1, 4 )
		: Is( id, Paper ) ? "/Game/audio/effects/physics/break/break_paper_" + Random.Shared.Next( 1, 4 )
		: "crate_break";
}
