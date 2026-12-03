using System;
using System.Collections.Generic;
using Votv.Signals;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvModuleSlot : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// One physical module slot (docs/computers.md §7.2, §8.4): the desk's physModSlots mod1..12 behind its bolted back panels,
/// and the radar console's meshslot1..4. Use with a held module plugs it in; use on a filled slot pulls the module out as a
/// prop. While any desk screen is on its breaker and no Hot swap module (32) is installed, touching a module shocks the
/// player and trips the desk breakers (analogDScreenTest.explotano). The host owns the contents (VotvReceiver.Controls).
/// </summary>
[Title( "VotV Module Slot" ), Category( "Voices of the Void" ), Icon( "memory" )]
public sealed partial class VotvModuleSlot : Component, Component.IPressable
{
	/// <summary>0–11 desk (mod1..12), 12–15 radar (meshslot1..4).</summary>
	[Property] public int Index { get; set; }
	/// <summary>The module card drawn while the slot is filled (the desk's mod mesh, or one added on the radar slot).</summary>
	[Property] public ModelRenderer Card { get; set; }

	public const string ModuleMesh = "/Game/meshes/physmodule/physmodule";

	/// <summary>enum_physicalModules display names (docs/computers.md §8.4); 8–19 and 33 are ATV modules.</summary>
	static readonly string[] Names =
	{
		"Empty", "Global alert", "Spectrogram visualisation", "Automatic signal processing", "Automatic polarity detection",
		"Autosave signals", "Storm filter", "Keyboard remote control", "", "", "", "", "", "", "", "", "", "", "", "",
		"Lightning prediction", "Log tape compression", "Radar colors", "Radar alarm", "Radar radius", "Radar path drawing",
		"Radar radial ping", "Processing module LV1", "Processing module LV2", "Processing module LV3", "Coordinate auto rotation",
		"Coordinate triangle visualiser", "Hot swap",
	};

	public static string ModuleName( int id ) => id >= 0 && id < Names.Length && Names[id].Length > 0 ? Names[id] : "ATV module";

	/// <summary>prop_physModule_* class suffix → module id (inferred from the class names; untitled_1 places none).</summary>
	static readonly Dictionary<string, int> ByClass = new( StringComparer.OrdinalIgnoreCase )
	{
		["serveralert"] = 1, ["spectrogram"] = 2, ["autosig"] = 3, ["autopol"] = 4, ["autosavesig"] = 5, ["stormfilter"] = 6,
		["keyboardremote"] = 7, ["lightning"] = 20, ["tapeCompression"] = 21, ["radarColors"] = 22, ["radarAlarm"] = 23,
		["radarRadius"] = 24, ["radarTracking"] = 25, ["radarRadial"] = 26, ["coordTriRot"] = 30, ["coordTriVis"] = 31,
		["hotswap"] = 32,
	};

	public static int ModuleOfClass( string cls )
	{
		const string prefix = "prop_physModule_";
		if ( cls == null || !cls.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) return 0;
		var key = cls[prefix.Length..];
		if ( key.EndsWith( "_C" ) ) key = key[..^2];
		return ByClass.GetValueOrDefault( key );
	}

	/// <summary>
	/// The back panel covering a desk slot, or -1 (radar). From the untitled_1 transforms: mod1–4 sit behind lid1 (TL),
	/// mod5–8 behind lid2 (BL), mod9–12 behind lid4 (BR); lid3_no (TR) covers nothing and never moves.
	/// </summary>
	public static int PanelOf( int slot ) => slot switch { < 0 => -1, < 4 => 0, < 8 => 1, < 12 => 3, _ => -1 };

	/// <summary>A loose, physics-simulated VotV pickup (module, wrench, dropped panel). Runtime drops are network-spawned by the host.</summary>
	internal static GameObject Prop( Model model, Transform at, string name, VotvItemKind kind, int moduleId = 0, bool spawn = true )
	{
		if ( model is not { IsError: false } ) return null;
		var go = new GameObject( true, name ) { WorldTransform = at, NetworkMode = NetworkMode.Object };
		go.AddComponent<ModelRenderer>().Model = model;
		if ( model.Physics is null )
		{
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale) = (model.Bounds.Center, Vector3.Max( model.Bounds.Size, Vector3.One ));
		}
		else go.AddComponent<ModelCollider>().Model = model;
		go.AddComponent<Rigidbody>();
		var meta = go.AddComponent<VotvPropMeta>();
		(meta.DisplayName, meta.Kind, meta.ModuleId, meta.ModelPath, meta.Weight) = (name, kind, moduleId, model.ResourcePath, 1);
		if ( spawn ) go.NetworkSpawn();
		return go;
	}

	VotvReceiver receiver;
	VotvReceiver Receiver => receiver.IsValid() ? receiver : (receiver = VotvReceiver.Of( Scene ));
	int Module => Receiver?.Controls.Modules is { } m && Index < m.Length ? m[Index] : 0;
	bool Covered => PanelOf( Index ) is var p && p >= 0 && !(Receiver?.Controls.Panels is { } open && p < open.Length && open[p]);
	static int HeldModule() => VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Module ? VotvShared.HeldModuleId?.Invoke() ?? 0 : 0;

	int shown = -1;
	GameObject flash;
	RealTimeUntil flashEnd;

	protected override void OnStart()
	{
		if ( GetComponent<Collider>() != null ) return;
		var bounds = Card?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 4 );
		var box = AddComponent<BoxCollider>();
		(box.Center, box.Scale, box.Static) = (bounds.Center, Vector3.Max( bounds.Size, Vector3.One * 2 ), true);
	}

	public bool CanPress( Component.IPressable.Event e ) => !Covered;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		if ( Covered ) return null;
		var module = Module;
		var held = HeldModule();
		if ( module != 0 ) return new( ModuleName( module ), "memory", "Pull the module out" );
		if ( held != 0 ) return new( "Module slot", "memory", SignalReceiver.Fits( Index, held ) ? $"Plug in {ModuleName( held )}" : "This module is not compatible" );
		return new( "Module slot", "memory", Index >= SignalReceiver.DeskSlots ? "Empty. Takes radar modules" : "Empty. Hold a module to plug it in" );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } player || Receiver is not { } r || Covered ) return false;
		var module = Module;
		var held = HeldModule();
		if ( module == 0 && held == 0 ) return Deny( "Slot is empty" );
		if ( module == 0 && !SignalReceiver.Fits( Index, held ) ) return Deny( "This module is not compatible" );
		if ( Live( r ) )
		{
			Shock( player );
			r.WorldCommand( $"shock {Index}" );
			return true;
		}
		if ( module == 0 ) { VotvShared.ConsumeHeldItem?.Invoke(); r.WorldCommand( $"plug {Index} {held}" ); }
		else r.WorldCommand( $"unplug {Index}" );
		return true;
	}

	bool Deny( string hint )
	{
		VotvAudio.Play( "deny", WorldPosition, .5f, 1, 400 );
		VotvShared.ShowToast( hint );
		return true;
	}

	/// <summary>The client's view of <see cref="SignalReceiver.ColdSwapLocked"/>: a desk screen powered and no Hot swap (32).</summary>
	static bool Live( VotvReceiver r ) => r.Desk?.Power is { Length: >= 4 } p && (p[0] || p[1] || p[2] || p[3])
		&& Array.IndexOf( r.Controls.Modules ?? Array.Empty<int>(), 32 ) < 0;

	void Shock( PlayerController player )
	{
		VotvAudio.Play( "shock", WorldPosition, 1, 1, 900 );
		VotvShared.ShowToast( "ZAP! Turn off computer power downstairs before swapping modules!" );
		player.Jump( (player.WorldPosition - WorldPosition).WithZ( 0 ).Normal * 260 + Vector3.Up * 140 );
		foreach ( var c in Scene.GetAllComponents<VotvComputer>().Where( c => c.WorldPosition.Distance( WorldPosition ) < 400 ) )
			c.Flash( "SHORT CIRCUIT: breakers tripped" );
		if ( flash.IsValid() ) flash.Destroy();
		flash = new GameObject( GameObject, true, "Spark" ) { NetworkMode = NetworkMode.Never };
		var light = flash.AddComponent<PointLight>();
		(light.LightColor, light.Radius, light.Shadows) = (new Color( .6f, .8f, 1f ) * 12, 120, false);
		flashEnd = .15f;
	}

	/// <summary>Host: the pulled module drops in front of the slot, toward the player.</summary>
	internal GameObject Drop( int id, PlayerController player )
	{
		var toward = (player.WorldPosition - WorldPosition).WithZ( 0 ).Normal;
		return Prop( Card?.Model, WorldTransform.WithPosition( WorldPosition + toward * 8 + Vector3.Up * 2 ), $"Module: {ModuleName( id )}", VotvItemKind.Module, id );
	}

	protected override void OnUpdate()
	{
		if ( flash.IsValid() && flashEnd ) flash.Destroy();
		var module = Module;
		if ( module == shown ) return;
		if ( shown >= 0 )
		{
			// panel_radar.soundPlugModule: drive_in / drive_out.
			VotvAudio.Play( module != 0 ? "drive_in" : "drive_out", WorldPosition, .6f, 1, 500 );
			try { VotvShared.OnModuleChanged?.Invoke( module != 0 ? module : shown, module != 0 ); }
			catch { }
		}
		shown = module;
		if ( Card.IsValid() ) Card.Enabled = module != 0;
	}

	protected override void OnDestroy()
	{
		if ( flash.IsValid() ) flash.Destroy();
	}
}
