using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvBackPanel : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// One of the main desk's four bolted back panels (analogDScreenTest lid1..4 = deskp_deskBackPanel_TL/BL/TR/BR,
/// docs/computers.md §8.4). Using it with a wrench unscrews it (three turns, metal_scrape) and it drops as a loose
/// prop, exposing the module slots behind; a wrench on the empty bolt rail bolts it back. lid3_no (TR) never moves.
/// The host owns the bolted state (VotvReceiver.Controls.Panels).
/// </summary>
[Title( "VotV Desk Back Panel" ), Category( "Voices of the Void" ), Icon( "hardware" )]
public sealed partial class VotvBackPanel : Component, Component.IPressable
{
	/// <summary>0 TL (lid1), 1 BL (lid2), 2 TR (lid3_no), 3 BR (lid4).</summary>
	[Property] public int Index { get; set; }
	public bool Removable => Index != 2;

	static readonly string[] Corners = { "TL", "BL", "TR", "BR" };
	const int Turns = 3;
	const float TurnTime = .35f;

	VotvReceiver receiver;
	VotvReceiver Receiver => receiver.IsValid() ? receiver : (receiver = VotvReceiver.Of( Scene ));
	bool Open => Receiver?.Controls.Panels is { } p && Index < p.Length && p[Index];
	static bool Wrench => VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Wrench;

	ModelRenderer renderer;
	BoxCollider box;
	BBox bounds;
	bool? shown;
	int turned = -1;
	RealTimeSince sinceTurn;

	protected override void OnStart()
	{
		renderer = GetComponent<ModelRenderer>();
		bounds = renderer?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 10 );
		// TL/BL/BR don't collide in VotV (only the fixed TR does); this box is both the use target and what hides the slots.
		box = AddComponent<BoxCollider>();
		box.Static = true;
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		!Removable ? new( "Back panel", "hardware", "This panel does not move" )
		: Open ? new( "Empty panel rail", "hardware", Wrench ? "Bolt the panel back on" : "Hold a wrench to bolt the panel back on" )
		: new( "Back panel", "hardware", Wrench ? "Unscrew the panel" : "This panel is bolted. Hold a wrench!" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } || turned >= 0 ) return false;
		if ( !Removable || !Wrench )
		{
			VotvAudio.Play( "panel_clink", WorldPosition, .6f, 1, 500 );
			VotvShared.ShowToast( !Removable ? "This panel does not move" : Open ? "Hold a wrench to bolt the panel back on" : "This panel is bolted — hold a wrench!" );
			return true;
		}
		// unscrewPanel: a short timed sequence (VotV shows ui_linearProgress) of wrench turns.
		turned = 0;
		sinceTurn = TurnTime;
		return true;
	}

	/// <summary>Host: the unscrewed panel drops toward the player as a loose prop.</summary>
	internal GameObject Drop( PlayerController player )
	{
		var toward = (player.WorldPosition - WorldPosition).WithZ( 0 ).Normal;
		return VotvModuleSlot.Prop( renderer?.Model, WorldTransform.WithPosition( WorldPosition + toward * 10 + Vector3.Up * 2 ),
			$"deskpanel_{Corners[Index]}", VotvItemKind.Generic );
	}

	protected override void OnUpdate()
	{
		if ( turned >= 0 && sinceTurn >= TurnTime )
		{
			sinceTurn = 0;
			if ( turned++ < Turns ) VotvAudio.Play( "nail", WorldPosition, .45f, .9f + .1f * turned, 400 );
			else { turned = -1; Receiver?.WorldCommand( $"panel {Index}" ); }
		}
		var open = Open;
		if ( shown == open ) return;
		if ( shown != null ) VotvAudio.Play( "metal_scrape", WorldPosition, .7f, 1, 600 );
		shown = open;
		if ( renderer.IsValid() ) renderer.Enabled = !open;
		if ( !box.IsValid() ) return;
		// Unbolted, only the bottom bolt rail stays pressable so the module slots behind are reachable.
		var size = Vector3.Max( bounds.Size, Vector3.One );
		box.Center = open ? bounds.Center.WithZ( bounds.Mins.z + size.z * .06f ) : bounds.Center;
		box.Scale = open ? size.WithZ( size.z * .12f ) : size;
	}
}
