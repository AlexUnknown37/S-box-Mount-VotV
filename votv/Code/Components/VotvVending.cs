using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>
/// VotV's <c>prop_vending</c>, <c>prop_vending_soda</c>, and <c>prop_coffeevending</c> machines.
/// Players spend shared points to dispense real VotV snacks, sodas, or fresh coffee cups right at the machine.
/// </summary>
[Title( "VotV Vending Machine" ), Category( "Voices of the Void" ), Icon( "local_cafe" )]
public sealed class VotvVending : Component, Component.IPressable
{
	public const string ModalKind = "vending";

	/// <summary>"coffee", "soda", or "snack".</summary>
	[Property] public string Kind { get; set; } = "snack";

	static readonly (string Id, string Label, int Price)[] CoffeeMenu =
	{
		("cup_c", "Hot Coffee", 5),
		("sn_soda_5", "Wug Energy", 8),
	};

	static readonly (string Id, string Label, int Price)[] SodaMenu =
	{
		("sn_soda_0", "Fanc Soda", 6),
		("sn_soda_1", "Meow Soda", 6),
		("sn_soda_3", "Penny Soda", 6),
		("sn_soda_4", "Shrimp Soda", 7),
		("sn_soda_5", "Wug Energy", 10),
		("sn_soda_6", "Xeta Cola", 6),
	};

	static readonly (string Id, string Label, int Price)[] SnackMenu =
	{
		("sn_candy_0", "Candy Bar", 5),
		("sn_candy_1", "Chocolate Bar", 6),
		("sn_chips_0", "Potato Chips", 7),
		("sn_chips_1", "Cheese Puffs", 7),
		("sn_soda_1", "Cold Soda", 6),
		("burger", "Vending Burger", 12),
	};

	(string Id, string Label, int Price)[] Items => Kind switch
	{
		"coffee" => CoffeeMenu,
		"soda" => SodaMenu,
		_ => SnackMenu
	};

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( Kind == "coffee" ? "Coffee Machine" : Kind == "soda" ? "Soda Machine" : "Vending Machine",
			Kind == "coffee" ? "local_cafe" : "local_convenience_store", "Use to buy snacks / drinks" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null || !system.IsVotvMode ) { VotvShared.ShowToast( "Enter VotV mode (P) to use the vending machine." ); return true; }
		system.OpenModal( ModalKind, root => BuildUi( system, root ) );
		return true;
	}

	void BuildUi( VotvPlayerSystem system, Panel root )
	{
		var recv = VotvReceiver.Of( Scene );
		var points = recv.IsValid() ? recv.Desk.Credits : 0;
		var title = Kind == "coffee" ? "COFFEE MACHINE" : Kind == "soda" ? "SODA VENDING" : "SNACK VENDING";
		var win = VotvUi.Window( root, title, system.CloseModal );
		win.Add.Label( $"Available Points: {points} pts", "dim" );
		var list = win.Add.Panel( "list" );
		foreach ( var (id, label, price) in Items )
		{
			if ( VotvPropCatalog.Catalog?.Props.ContainsKey( id ) != true ) continue;
			var row = list.Add.Panel( "row" );
			row.Add.Label( label, "name" );
			row.Add.Label( $"{price} pts", "dim" );
			VotvUi.Button( row, "BUY", () =>
			{
				RequestVend( id );
				system.CloseModal();
			}, points >= price );
		}
	}

	[Rpc.Host]
	public void RequestVend( string propId )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvVending>()?.GetMethod( nameof( RequestVend ) );
		if ( method == null ) { if ( Networking.IsHost ) HostVend( propId ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestVend ), TypeName = typeof( VotvVending ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostVend( propId )
		};
		__rpc_Wrapper( in wrapped, propId ?? "" );
#else
		HostVend( propId );
#endif
	}

	void HostVend( string propId )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 ) ) return;
		var entry = Items.FirstOrDefault( x => string.Equals( x.Id, propId, StringComparison.OrdinalIgnoreCase ) );
		if ( string.IsNullOrEmpty( entry.Id ) || VotvPropCatalog.Catalog?.Props.ContainsKey( entry.Id ) != true ) return;
		var recv = VotvReceiver.Of( Scene );
		if ( !recv.IsValid() || !recv.TrySpendPoints( entry.Price ) )
		{
			VotvAudio.PlayNetworked( "deny", WorldPosition, .6f );
			return;
		}
		var spawnPos = WorldPosition + WorldRotation.Forward * 24f + Vector3.Up * 18f;
		if ( !VotvPropCatalog.Spawn( entry.Id, spawnPos, WorldRotation, WorldRotation.Forward * 35f + Vector3.Up * 20f ).IsValid() )
		{
			recv.AddPoints( entry.Price );
			VotvAudio.PlayNetworked( "deny", WorldPosition, .6f );
			return;
		}
		VotvAudio.PlayNetworked( "/Game/audio/effects/button_computer_click", WorldPosition, .7f );
		VotvAudio.PlayNetworked( "/Game/audio/effects/physics/impact/impact_metal_0001", spawnPos, .6f );
	}
}
