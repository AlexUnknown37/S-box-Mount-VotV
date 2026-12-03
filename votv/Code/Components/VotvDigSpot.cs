using System;
using System.Collections.Generic;

namespace Votv;

/// <summary>
/// A VotV dirthole_item_C: something buried (its @name, a list_props id such as g_bone_0 or reginald) that a shovel
/// digs up and a metal detector finds. dirthole_rake_C patches are spots with nothing in them.
/// </summary>
/// <remarks>
/// Registers <see cref="VotvShared.NearestDigSpot"/> and <see cref="VotvShared.DigAt"/>; digging is host-authoritative
/// (<see cref="Dug"/> is synced), the item is a real networked pak prop.
/// </remarks>
[Title( "VotV Dig Spot" ), Category( "Voices of the Void" ), Icon( "landslide" )]
public sealed class VotvDigSpot : Component
{
	/// <summary>list_props id buried here, or empty for plain dirt.</summary>
	[Property] public string ItemId { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Dug { get; set; }
#pragma warning restore CS0618

	static readonly List<VotvDigSpot> Live = new();

	bool HasItem => !string.IsNullOrEmpty( ItemId ) && !Dug;

	protected override void OnEnabled() => Live.Add( this );
	protected override void OnDisabled() => Live.Remove( this );

	/// <summary>Spots of the active scene only; drops any an unloaded scene left behind.</summary>
	static IEnumerable<VotvDigSpot> Spots()
	{
		Live.RemoveAll( s => !s.IsValid() );
		var scene = Game.ActiveScene;
		return Live.Where( s => s.Scene == scene );
	}

	protected override void OnStart()
	{
		VotvShared.NearestDigSpot ??= Nearest;
		VotvShared.DigAt ??= DigAt;
		VotvPropCatalog.Register();
	}

	/// <summary>The closest spot still holding something within <paramref name="range"/> of <paramref name="position"/>.</summary>
	public static (Vector3 Position, string ItemId)? Nearest( Vector3 position, float range )
	{
		VotvDigSpot best = null;
		var bestDistance = range;
		foreach ( var spot in Spots() )
		{
			if ( !spot.HasItem ) continue;
			var d = spot.WorldPosition.Distance( position );
			if ( d <= bestDistance ) (best, bestDistance) = (spot, d);
		}
		return best is null ? null : (best.WorldPosition, best.ItemId);
	}

	/// <summary>Digs the nearest spot within <paramref name="radius"/>: a toast for the digger, or null if there is none.</summary>
	public static string DigAt( Vector3 position, float radius )
	{
		VotvDigSpot best = null;
		var bestDistance = radius;
		foreach ( var spot in Spots() )
		{
			if ( spot.Dug ) continue;
			var d = spot.WorldPosition.Distance( position );
			if ( d <= bestDistance ) (best, bestDistance) = (spot, d);
		}
		if ( best is null ) return null;
		if ( !best.HasItem )
		{
			VotvShared.Play( "dig", best.WorldPosition );
			return "Just dirt.";
		}
		var name = VotvShared.ResolvePropId?.Invoke( best.ItemId )?.DisplayName ?? best.ItemId;
		// On the host, dig directly: a nested RPC call would reset Rpc.Caller to the host and fail the client's range check
		// (VotvWorldSync.HostDig already checked the real caller).
		if ( Networking.IsHost ) best.Unearth();
		else best.RequestDig();
		return $"Dug up: {name}";
	}

	[Rpc.Host]
	public void RequestDig()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvDigSpot>()?.GetMethod( nameof( RequestDig ) );
		if ( method == null ) { if ( Networking.IsHost ) HostDig(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestDig ), TypeName = typeof( VotvDigSpot ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostDig
		};
		__rpc_Wrapper( in wrapped );
#else
		HostDig();
#endif
	}

	void HostDig()
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		Unearth();
	}

	void Unearth()
	{
		if ( !Networking.IsHost || !HasItem ) return;
		Dug = true;
		VotvAudio.PlayNetworked( "dig", WorldPosition );
		VotvPropCatalog.Spawn( ItemId, WorldPosition + Vector3.Up * 10, Rotation.Random, Vector3.Up * 150 );
	}
}
