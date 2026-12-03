using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDriveSlot : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// The desk's driveSlot_comp (processing) or driveSlot_play (playback) port, a driveSlot_C child actor
/// (docs/computers.md §2.1, §8.4). Use while carrying a drive slides it in; use on a loaded slot ejects it.
/// </summary>
[Title( "VotV Drive Slot" ), Category( "Voices of the Void" ), Icon( "save" )]
public sealed partial class VotvDriveSlot : Component, Component.IPressable
{
	/// <summary>"Processing" (driveSlot_comp) or "Playback" (driveSlot_play).</summary>
	[Property] public string StationName { get; set; }

	VotvComputer station;
	internal VotvComputer Station => station.IsValid() ? station
		: (station = Scene.GetAllComponents<VotvComputer>().Where( c => c.Station == StationName ).MinBy( c => c.WorldPosition.Distance( WorldPosition ) ));

	// Host: the drive sliding in.
	VotvComputer seated;
	Vector3 from;
	float slide = 1;

	protected override void OnStart()
	{
		var box = AddComponent<BoxCollider>();
		(box.Scale, box.Static) = (new Vector3( 4, 4, 3 ), true);
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => Station is not { } s ? null
		: string.IsNullOrEmpty( s.Readout ) ? new( "Drive slot", "save", "Insert a carried drive" ) : new( "Drive slot", "eject", $"{s.Readout}  ·  Eject drive" );

	public bool Press( Component.IPressable.Event e ) => e.Source is PlayerController { IsProxy: false } && Use( Station );

	/// <summary>
	/// Drive-slot use (desk slots and the drone console): eject a loaded drive, else insert the carried world drive (which
	/// keeps its recording), else an inventory drive (VotV mode), which goes in blank.
	/// </summary>
	internal static bool Use( VotvComputer station )
	{
		if ( !station.IsValid() ) return false;
		// The host knows who carries what; a client only knows its inventory, so it hands that over and the host
		// still prefers a carried world drive.
		var carrying = Networking.IsHost && station.Scene.GetAllComponents<VotvComputer>().Any( c => c.Carrier.IsValid() && !c.Carrier.IsProxy );
		if ( !string.IsNullOrEmpty( station.Readout ) ) station.SendCommand( "eject" );
		else if ( !carrying && VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Drive )
		{
			// The host clones a blank from one of the map's drives (VotvReceiver.BlankDrive); with none it refuses.
			if ( !station.Scene.GetAllComponents<VotvComputer>().Any( c => c.Station == "Drive" ) )
			{
				VotvShared.ShowToast( "There is no blank drive to load on this map." );
				return true;
			}
			if ( station.HeldInsert is not null ) return true; // still waiting on the host
			// Like a refused module plug, a refused insert must not cost the drive: it is only taken from the hand once the
			// host reports the slot loaded (SettleHeldInsert), so a refusal or a lost request leaves it in the inventory.
			station.HeldInsert = 3;
			station.SendCommand( "insertheld" );
		}
		else station.SendCommand( "insert" );
		return true;
	}

	/// <summary>Every frame on the station: takes the inventory drive once the slot shows loaded, or gives up after the wait.</summary>
	internal static void SettleHeldInsert( VotvComputer station )
	{
		if ( station.HeldInsert is not { } wait ) return;
		if ( !string.IsNullOrEmpty( station.Readout ) )
		{
			station.HeldInsert = null;
			if ( VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Drive ) VotvShared.ConsumeHeldItem?.Invoke();
		}
		else if ( wait <= 0 ) station.HeldInsert = null;
	}

	/// <summary>Host: the drive starts a few inches out toward the operator and slides into the port.</summary>
	internal void Seat( VotvComputer drive, PlayerController player )
	{
		seated = drive;
		from = (player.EyePosition - WorldPosition).Normal * 5;
		slide = 0;
		// shortcut: aligned to the drivePort box; check in game that the cooked drive mesh faces the slot this way.
		drive.WorldRotation = WorldRotation;
		drive.WorldPosition = WorldPosition + from;
	}

	protected override void OnUpdate()
	{
		if ( slide >= 1 || !seated.IsValid() || !Networking.IsHost ) return;
		slide = MathF.Min( 1, slide + Time.Delta * 4 );
		seated.WorldPosition = WorldPosition + from * (1 - slide);
	}
}
