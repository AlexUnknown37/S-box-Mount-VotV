using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDriveSlot : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// The desk's driveSlot_comp (processing) or driveSlot_play (playback) port, a driveSlot_C child actor
/// (docs/computers.md §2.1, §8.4, docs/grab-and-drives.md). A drive that touches the port goes in (drivePort overlap →
/// putDriveIn), use with a drive in hand puts that one in (playerUsedOn), use on a loaded slot pulls it out.
/// </summary>
[Title( "VotV Drive Slot" ), Category( "Voices of the Void" ), Icon( "save" )]
public sealed partial class VotvDriveSlot : Component, Component.IPressable
{
	/// <summary>The drivePort box: BoxExtent 5 × 12 × 5 cm at the actor's origin.</summary>
	static readonly Vector3 Port = new Vector3( 10, 24, 10 ) * UnrealSpace.Scale;

	/// <summary>"Processing" (driveSlot_comp) or "Playback" (driveSlot_play).</summary>
	[Property] public string StationName { get; set; }

	VotvComputer station;
	internal VotvComputer Station => station.IsValid() ? station
		: (station = Scene.GetAllComponents<VotvComputer>().Where( c => c.Station == StationName ).MinBy( c => c.WorldPosition.Distance( WorldPosition ) ));

	/// <summary>Host: driveSlot @isRecentlyDetached, the drive just pulled out, not taken back until it has left the port.</summary>
	internal VotvComputer Detached;

	protected override void OnStart()
	{
		// A use box the drive can pass into (Interact finds "votv-usable" triggers).
		var box = AddComponent<BoxCollider>();
		(box.Scale, box.IsTrigger, box.Static) = (Port, true, true);
		Tags.Add( "votv-usable" );
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => Station is not { } s ? null
		: string.IsNullOrEmpty( s.Readout ) ? new( "Drive slot", "save", "Put in the drive in hand" ) : new( "Drive slot", "eject", $"{s.Readout}  ·  Pull out drive" );

	public bool Press( Component.IPressable.Event e ) => e.Source is PlayerController { IsProxy: false } && Use( Station );

	/// <summary>Drive-slot use (desk slots and the drone console): pull out a loaded drive, else put in the drive in hand.</summary>
	internal static bool Use( VotvComputer station )
	{
		if ( !station.IsValid() ) return false;
		if ( !string.IsNullOrEmpty( station.Readout ) ) station.SendCommand( "eject" );
		else if ( !VotvWorldSync.InsertHeldDrive( station.GameObject ) ) VotvShared.ShowToast( "Hold a drive to put it in, or push one into the slot." );
		return true;
	}

	/// <summary>Host, every frame: a free drive touching the port goes in (driveSlot overlap @54..168 → putDriveIn).</summary>
	protected override void OnUpdate()
	{
		if ( !Networking.IsHost || Station is not { } s || s.Inserted.IsValid() ) return;
		var touching = Scene.FindInPhysics( BBox.FromPositionAndSize( Vector3.Zero, Port ).Transform( WorldTransform ) )
			.Select( g => g.GetComponentInParent<VotvComputer>() )
			.Where( c => c.IsValid() && c.Active && c.Station == "Drive" && !c.Dock.IsValid() ).Distinct().ToList();
		// The port's end overlap clears isRecentlyDetached.
		if ( Detached.IsValid() && !touching.Contains( Detached ) ) Detached = null;
		if ( touching.FirstOrDefault( d => d != Detached ) is { } drive ) s.Receiver?.Insert( s, drive );
	}
}
