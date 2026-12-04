using System;
using System.Collections.Generic;

namespace Votv;

/// <summary>
/// VotV's subAreaTransition: walking into the trigger moves the player to <see cref="Destination"/> in the other area.
/// Each player teleports themselves, so it works in multiplayer.
/// </summary>
/// <remarks>
/// As in VotV (docs/cave-generator.md): entering the cave lands on its authored mainPlayer spot and remembers where the
/// player stood outside; leaving returns them there (saveSlot.playerTransform), else to the first verified
/// <see cref="Fallbacks"/> spot outside the cave mouth. Arrivals ignore every transition for <see cref="Cooldown"/>.
/// </remarks>
[Title( "VotV Area Transition" ), Category( "Voices of the Void" ), Icon( "door_front" )]
public sealed class VotvAreaTransition : Component, Component.ITriggerListener
{
	/// <summary>The VotV area this leads to, e.g. "sl_caves", or "untitled_1" for the way back to the overworld.</summary>
	[Property] public string Area { get; set; }

	[Property] public GameObject Destination { get; set; }

	/// <summary>The way back: return players to where they entered from (subAreaTransition @exit).</summary>
	[Property] public bool Exit { get; set; }

	/// <summary>Exit only: spots outside the entrance tried in order when a player has no saved one.</summary>
	[Property] public List<GameObject> Fallbacks { get; set; } = new();

	/// <summary>Exit only: the entrance trigger's centre; a fallback must be in clear line of sight from it.</summary>
	[Property] public Vector3 FallbackOrigin { get; set; }

	const float Cooldown = 1.5f;

	/// <summary>Per player object: where they stood before entering the sub-area, and when they last teleported.</summary>
	static readonly Dictionary<Guid, Transform> Saved = new();
	static readonly Dictionary<Guid, RealTimeSince> LastTeleport = new();

	public void OnTriggerEnter( Collider other )
	{
		var player = other.GameObject.Root.GetComponentInChildren<PlayerController>();
		if ( !player.IsValid() || player.IsProxy ) return;
		var id = player.GameObject.Id;
		if ( LastTeleport.TryGetValue( id, out var since ) && since < Cooldown ) return;

		Transform target;
		if ( !Exit )
		{
			if ( !Destination.IsValid() ) return;
			Saved[id] = OutsideSpot( player );
			target = Destination.WorldTransform;
		}
		else if ( Saved.Remove( id, out var saved ) ) target = saved;
		else if ( Fallback() is { } spot ) target = spot;
		else if ( Destination.IsValid() ) target = Destination.WorldTransform;
		else return;

		Teleport( player, target );
		LastTeleport[id] = 0;
		// VotV reloads untitled_1 on the way back, re-running the den's BeginPlay checks.
		if ( Exit ) VotvAntibreatherDen.ReturnedFromCaves( Scene );
	}

	/// <summary>Where the player stands now, stepped back out of this trigger and put on the ground.</summary>
	Transform OutsideSpot( PlayerController player )
	{
		var away = (player.WorldPosition - WorldPosition).WithZ( 0 );
		if ( away.Length < 1 ) away = -player.EyeAngles.ToRotation().Forward.WithZ( 0 );
		away = away.Normal;
		var spot = Ground( player.WorldPosition + away * 48, player.GameObject ) ?? player.WorldPosition;
		return new Transform( spot, Rotation.LookAt( away ) );
	}

	/// <summary>The first fallback with ground under it and nothing between it and the entrance.</summary>
	Transform? Fallback()
	{
		foreach ( var f in Fallbacks )
		{
			if ( !f.IsValid() ) continue;
			var spot = f.WorldPosition;
			var view = Scene.Trace.Ray( FallbackOrigin, spot + Vector3.Up * 36 ).Run();
			if ( view.Hit || Ground( spot, null ) is not { } ground ) continue;
			return new Transform( ground, f.WorldRotation );
		}
		return null;
	}

	/// <summary>Ground below <paramref name="position"/> (from 64 in above it, up to 400 in down), or null.</summary>
	Vector3? Ground( Vector3 position, GameObject ignore )
	{
		var trace = Scene.Trace.Ray( position + Vector3.Up * 64, position + Vector3.Down * 400 );
		if ( ignore.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( ignore );
		var hit = trace.Run();
		return hit.Hit && !hit.StartedSolid ? hit.EndPosition + Vector3.Up * 2 : null;
	}

	void Teleport( PlayerController player, Transform target )
	{
		// The cave's authored spot is a pawn's capsule centre; settle every arrival on the floor below it.
		player.WorldPosition = Ground( target.Position, player.GameObject ) ?? target.Position;
		player.Transform.ClearInterpolation();
		player.EyeAngles = target.Rotation.Angles().WithPitch( 0 ).WithRoll( 0 );
		if ( player.Body.IsValid() ) player.Body.Velocity = Vector3.Zero;
	}
}
