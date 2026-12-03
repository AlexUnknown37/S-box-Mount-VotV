using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvLightSwitch : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's lightswitch_C: use flips @a, swaps the plate mesh (lswitch_on/off) and runs its trigger_lightRoot, which
/// sets every @lights and @ambs actor active. Here <see cref="Lights"/> are the switched holders of those actors' lights.
/// </summary>
/// <remarks>
/// It toggles holder GameObjects under each light's own object: VotvReceiver's base power switch toggles the outer
/// "votv-base-light" object and VotvLightCuller the Light component, so the three never fight.
/// </remarks>
[Title( "VotV Light Switch" ), Category( "Voices of the Void" ), Icon( "toggle_on" )]
public sealed partial class VotvLightSwitch : Component, Component.IPressable
{
	[Property] public List<GameObject> Lights { get; set; } = new();
	/// <summary>The switch plate's renderer object, re-modelled on/off.</summary>
	[Property] public GameObject Plate { get; set; }
	[Property] public Model OnModel { get; set; }
	[Property] public Model OffModel { get; set; }
	/// <summary>The switched lamps' mesh objects, whose inst_lightInt_on/off slot follows the switch.</summary>
	[Property] public List<GameObject> Lamps { get; set; } = new();
	[Property] public Material LampOn { get; set; }
	[Property] public Material LampOff { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool On { get; set; } = true;
#pragma warning restore CS0618

	bool? _applied;
	bool _appliedPower = true;
	/// <summary>A late joiner's synced state can land a moment after the first apply; don't click for it.</summary>
	TimeSince _born;

	protected override void OnStart() => _born = 0;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => new( "Light switch", "lightbulb", On ? "Turn the lights off" : "Turn the lights on" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestToggle();
		return true;
	}

	internal void RefreshPower( bool powered )
	{
		if ( _appliedPower == powered ) return;
		_appliedPower = powered;
		SwapLampMaterials();
	}

	protected override void OnUpdate()
	{
		if ( _applied == On ) return;
		// Every machine clicks from the synced state, so the sound is never sent.
		if ( _applied is not null && (_born > 1f || Networking.IsHost) ) VotvShared.Play( "light_switch", WorldPosition );
		_applied = On;
		foreach ( var light in Lights ) if ( light.IsValid() ) light.Enabled = On;
		if ( Plate.IsValid() && Plate.GetComponent<ModelRenderer>() is { } renderer && (On ? OnModel : OffModel) is { } model ) renderer.Model = model;
		SwapLampMaterials();
	}

	/// <summary>A switched-off (or unpowered) lamp's glowing panel goes dark too: its inst_lightInt slot wears the off material.</summary>
	void SwapLampMaterials()
	{
		if ( LampOn is null || LampOff is null ) return;
		var lit = On && _appliedPower;
		foreach ( var lamp in Lamps )
		{
			if ( !lamp.IsValid() ) continue;
			foreach ( var r in lamp.GetComponentsInChildren<ModelRenderer>( true ) )
				for ( var i = 0; i < r.Materials.Count; i++ )
					if ( r.Materials.GetOriginal( i )?.ResourcePath?.Contains( "inst_lightint", StringComparison.OrdinalIgnoreCase ) == true )
						r.Materials.SetOverride( i, lit ? LampOn : LampOff );
		}
	}

	[Rpc.Host]
	public void RequestToggle()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvLightSwitch>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvLightSwitch ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostToggle
		};
		__rpc_Wrapper( in wrapped );
#else
		HostToggle();
#endif
	}

	void HostToggle()
	{
		if ( Networking.IsHost && VotvRpcGuard.CallerNear( Scene, WorldPosition, 200 ) ) On = !On;
	}
}
