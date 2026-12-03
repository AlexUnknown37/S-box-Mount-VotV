using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>The nine-slot equipment bar at the bottom centre (VotvSurvival's card has the bottom left), with the held item's hint above it.</summary>
sealed class VotvHotbarUi( VotvPlayerSystem system )
{
	const string Css = """
		.vh { font-family: Consolas; color: #e8e8e8; pointer-events: none; }
		.vh .dock { position: absolute; left: 0px; bottom: 20px; width: 100%; flex-direction: column; align-items: center; gap: 6px; }
		.vh .hint { font-size: 13px; color: #d0d0c8; text-shadow: 1px 1px 3px #000000; white-space: pre; }
		.vh .slots { flex-direction: row; gap: 4px; }
		.vh .slot { width: 72px; height: 58px; flex-shrink: 0; flex-direction: column; padding: 2px 4px; overflow: hidden; background-color: #10130fb8; border: 2px solid #8a8f8266; }
		.vh .slot.empty { opacity: 0.45; }
		.vh .slot.active { opacity: 1; background-color: #3a2400cc; border: 2px solid #FF8900; }
		.vh .key { font-size: 11px; color: #8a8f82; flex-shrink: 0; }
		.vh .slot.active .key { color: #FF8900; font-weight: bold; }
		.vh .item { width: 100%; flex-grow: 1; justify-content: center; align-items: center; text-align: center; font-size: 11px; overflow: hidden; }
		""";

	GameObject hud;
	Label hint;
	readonly (Panel Box, Label Name)[] slots = new (Panel, Label)[VotvInventory.HotbarSize];

	void Build()
	{
		hud = new GameObject( true, "VotV hotbar" ) { NetworkMode = NetworkMode.Never };
		var screen = hud.AddComponent<ScreenPanel>();
		screen.ZIndex = 96;
		var root = screen.GetPanel();
		root.StyleSheet.AddInline( Css, "votv-hotbar" );
		root.AddClass( "vh" );
		var dock = root.Add.Panel( "dock" );
		hint = dock.Add.Label( "", "hint" );
		var row = dock.Add.Panel( "slots" );
		for ( var i = 0; i < slots.Length; i++ )
		{
			var box = row.Add.Panel( "slot" );
			box.Add.Label( $"{i + 1}", "key" );
			slots[i] = (box, box.Add.Label( "", "item" ));
		}
	}

	/// <summary>Every frame; the bar only exists while it's visible.</summary>
	public void Update( bool visible )
	{
		if ( !visible ) { Clear(); return; }
		if ( !hud.IsValid() ) Build();
		var inventory = system.Inventory;
		for ( var i = 0; i < slots.Length; i++ )
		{
			var item = inventory.Hotbar[i];
			VotvUi.Set( slots[i].Name, item?.DisplayName ?? "" );
			slots[i].Box.SetClass( "empty", item == null );
			slots[i].Box.SetClass( "active", i == inventory.ActiveSlot );
		}
		var held = inventory.Equipped;
		var action = held == null ? "" : held.Kind == VotvItemKind.Food
			? $"LMB eat ({(held.UsesLeft > 0 ? held.UsesLeft : VotvSurvival.BitesFor( held.Token, held.DisplayName ))} left)"
			: VotvTools.Hint( held.Kind );
		VotvUi.Set( hint, held == null ? "" : $"{held.DisplayName}   {action}  ·  R stow  ·  G drop" );
		VotvUi.Show( hint, held != null );
	}

	public void Clear()
	{
		if ( hud.IsValid() ) hud.Destroy();
		hud = null;
	}
}
