using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>
/// VotV's prop_workbench / prop_workbench_portable crafting station driven directly by the pak's
/// <c>list_craftRecipes</c> (189 recipes) and <c>list_props.craftTag</c>.
/// Matches both physical props placed on top of the bench and items in the player's inventory,
/// supporting forward recipes and <c>reverse</c> disassembly.
/// </summary>
[Title( "VotV Workbench" ), Category( "Voices of the Void" ), Icon( "handyman" )]
public sealed class VotvWorkbench : Component, Component.IPressable
{
	public const string ModalKind = "workbench";
	const string CraftSound = "/Game/audio/effects/craft";

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		var onBench = PropsOnBench().Count;
		var sub = onBench > 0 ? $"{onBench} prop(s) on bench · Use to craft" : "Place items on bench or use inventory · E to craft";
		return new( "Workbench", "handyman", sub );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null || !system.IsVotvMode ) { VotvShared.ShowToast( "Enter VotV mode (P) to use the workbench." ); return true; }
		Open( system );
		return true;
	}

	List<VotvPropMeta> PropsOnBench()
	{
		var box = BBox.FromPositionAndSize( WorldPosition + Vector3.Up * 26f, new Vector3( 88f, 88f, 64f ) );
		return Scene.FindInPhysics( box )
			.Select( go => go.Components.Get<VotvPropMeta>( FindMode.EverythingInSelfAndAncestors ) )
			.Where( m => m.IsValid() && m.GameObject.Active && m.GameObject != GameObject && !m.GameObject.Name.Contains( "workbench", StringComparison.OrdinalIgnoreCase ) )
			.Distinct()
			.ToList();
	}

	static string PropTag( string propId ) =>
		!string.IsNullOrEmpty( propId ) && VotvPropCatalog.Catalog?.Props.TryGetValue( propId, out var p ) == true ? p.CraftTag ?? "" : "";

	static string CanonicalId( VotvPropMeta m )
	{
		if ( !string.IsNullOrEmpty( m.PropId ) ) return m.PropId;
		var cls = m.ActorClass ?? "";
		if ( cls.StartsWith( "prop_", StringComparison.OrdinalIgnoreCase ) ) cls = cls[5..];
		if ( cls.EndsWith( "_C", StringComparison.Ordinal ) ) cls = cls[..^2];
		return cls;
	}

	static string CanonicalId( VotvItem item )
	{
		if ( !string.IsNullOrEmpty( item.PropId ) ) return item.PropId;
		var cls = item.ActorClass ?? "";
		if ( cls.StartsWith( "prop_", StringComparison.OrdinalIgnoreCase ) ) cls = cls[5..];
		if ( cls.EndsWith( "_C", StringComparison.Ordinal ) ) cls = cls[..^2];
		return cls;
	}

	static bool MatchesRequirement( string req, string id, string tag )
	{
		if ( string.IsNullOrEmpty( req ) ) return false;
		if ( string.Equals( id, req, StringComparison.OrdinalIgnoreCase ) ) return true;
		if ( !string.IsNullOrEmpty( tag ) && string.Equals( tag, req, StringComparison.OrdinalIgnoreCase ) ) return true;
		// Allow prefix matches for variant ids like "scrap_metal" vs "scrap_metal_0" or "brick"
		if ( !string.IsNullOrEmpty( id ) && id.StartsWith( req + "_", StringComparison.OrdinalIgnoreCase ) ) return true;
		return false;
	}

	static string PrettyProp( string id )
	{
		if ( string.IsNullOrEmpty( id ) ) return "?";
		if ( VotvPropCatalog.Catalog?.Props.TryGetValue( id, out var p ) == true && !string.IsNullOrWhiteSpace( p.DisplayName ) )
			return p.DisplayName;
		return VotvItem.PrettyName( id );
	}

	sealed class Candidate
	{
		public string Id, Tag;
		public VotvPropMeta World;
		public VotvItem CarriedItem;
	}

	List<Candidate> GatherCandidates( VotvPlayerSystem system )
	{
		var list = new List<Candidate>();
		foreach ( var m in PropsOnBench() )
		{
			var id = CanonicalId( m );
			list.Add( new Candidate { Id = id, Tag = PropTag( id ), World = m } );
		}
		foreach ( var item in system.Inventory.Carried )
		{
			var id = CanonicalId( item );
			list.Add( new Candidate { Id = id, Tag = PropTag( id ), CarriedItem = item } );
		}
		return list;
	}

	static bool TryMatch( IReadOnlyList<string> reqs, List<Candidate> pool, out List<Candidate> chosen )
	{
		chosen = new List<Candidate>();
		if ( reqs.Count == 0 ) return false;
		var used = new bool[pool.Count];
		foreach ( var req in reqs )
		{
			var found = -1;
			// Prefer physical props on the bench first, then inventory items.
			for ( var i = 0; i < pool.Count; i++ )
			{
				if ( used[i] ) continue;
				if ( MatchesRequirement( req, pool[i].Id, pool[i].Tag ) ) { found = i; break; }
			}
			if ( found < 0 ) return false;
			used[found] = true;
			chosen.Add( pool[found] );
		}
		return true;
	}

	void Open( VotvPlayerSystem system )
	{
		system.OpenModal( ModalKind, root => BuildUi( system, root ) );
	}

	void BuildUi( VotvPlayerSystem system, Panel root )
	{
		var win = VotvUi.Window( root, "WORKBENCH CRAFTING", system.CloseModal );
		var recipes = VotvPropCatalog.Catalog?.Recipes ?? new();
		var pool = GatherCandidates( system );
		var onBench = pool.Count( c => c.World != null );

		var top = win.Add.Panel( "row" );
		top.Add.Label( $"On bench: {onBench}   ·   In pockets: {system.Inventory.Items.Count}   ·   {recipes.Count} VotV recipes loaded", "dim" );

		var cols = win.Add.Panel( "cols" );

		// Left column: craftable right now
		var left = cols.Add.Panel( "col" );
		left.Add.Label( "AVAILABLE TO CRAFT", "dim" );
		var availList = left.Add.Panel( "list" );

		var matched = new List<(Unreal.VotvCatalog.CraftRecipe Recipe, bool Reverse, List<Candidate> Used)>();
		foreach ( var r in recipes )
		{
			if ( r.Hidden && r.Id.StartsWith( "test_", StringComparison.OrdinalIgnoreCase ) ) continue;
			var allReqs = r.DepletingIngredients.Count > 0 ? r.Ingredients.Concat( r.DepletingIngredients ).ToList() : r.Ingredients;
			if ( TryMatch( allReqs, pool, out var used ) )
				matched.Add( (r, false, used) );
			else if ( r.Reverse && TryMatch( r.Results, pool, out var revUsed ) )
				matched.Add( (r, true, revUsed) );
		}

		if ( matched.Count == 0 )
		{
			availList.Add.Label( "No matching recipes from items on the bench or in your pockets.", "dim" );
			availList.Add.Label( "Place scrap, trash, drives, or components on top of the workbench and check the recipe book on the right.", "dim" );
		}
		else
		{
			foreach ( var (recipe, rev, used) in matched )
			{
				var row = availList.Add.Panel( "row" );
				var outputs = rev ? recipe.Ingredients : recipe.Results;
				var inputs = rev ? recipe.Results : recipe.Ingredients;
				var outText = string.Join( " + ", outputs.GroupBy( x => x, StringComparer.OrdinalIgnoreCase ).Select( g => g.Count() > 1 ? $"{PrettyProp( g.Key )} x{g.Count()}" : PrettyProp( g.Key ) ) );
				var inText = string.Join( " + ", inputs.GroupBy( x => x, StringComparer.OrdinalIgnoreCase ).Select( g => g.Count() > 1 ? $"{PrettyProp( g.Key )} x{g.Count()}" : PrettyProp( g.Key ) ) );
				var label = row.Add.Label( $"{(rev ? "[Disassemble] " : "")}{outText}  ←  {inText}", "name" );
				VotvUi.Button( row, "CRAFT", () =>
				{
					ExecuteCraft( system, recipe, rev );
					Open( system );
				} );
			}
		}

		// Right column: real list_craftRecipes reference book
		var right = cols.Add.Panel( "col" );
		right.Add.Label( "CRAFTING RECIPES (list_craftRecipes)", "dim" );
		var book = right.Add.Panel( "list" );
		foreach ( var r in recipes )
		{
			if ( r.Hidden ) continue;
			var outText = string.Join( " + ", r.Results.GroupBy( x => x, StringComparer.OrdinalIgnoreCase ).Select( g => g.Count() > 1 ? $"{PrettyProp( g.Key )} x{g.Count()}" : PrettyProp( g.Key ) ) );
			var inText = string.Join( " + ", r.Ingredients.GroupBy( x => x, StringComparer.OrdinalIgnoreCase ).Select( g => g.Count() > 1 ? $"{PrettyProp( g.Key )} x{g.Count()}" : PrettyProp( g.Key ) ) );
			var row = book.Add.Panel( "row" );
			row.Add.Label( outText, "name" );
			row.Add.Label( inText, "dim" );
		}
	}

	void ExecuteCraft( VotvPlayerSystem system, Unreal.VotvCatalog.CraftRecipe recipe, bool reverse )
	{
		var pool = GatherCandidates( system );
		var reqs = reverse ? recipe.Results
			: (recipe.DepletingIngredients.Count > 0 ? recipe.Ingredients.Concat( recipe.DepletingIngredients ).ToList() : recipe.Ingredients);
		if ( !TryMatch( reqs, pool, out var used ) )
		{
			system.Toast( "Missing ingredients." );
			return;
		}

		var sync = VotvWorldSync.Find( Scene );
		foreach ( var c in used )
		{
			if ( c.World.IsValid() )
			{
				if ( sync.IsValid() ) sync.RequestDiscardWorld( c.World.GameObject.Id );
				else c.World.GameObject.Enabled = false;
			}
			else if ( c.CarriedItem != null ) system.Inventory.Consume( c.CarriedItem );
		}

		// Spawn outputs on top of the workbench.
		var outputs = reverse ? recipe.Ingredients : recipe.Results;
		var basePos = WorldPosition + Vector3.Up * 38f;
		var craftedNames = new List<string>();
		for ( var i = 0; i < outputs.Count; i++ )
		{
			var outId = outputs[i];
			craftedNames.Add( PrettyProp( outId ) );
			var offset = new Vector3( (i % 3 - 1) * 10f, (i / 3) * 10f, i * 4f );
			var pos = basePos + WorldRotation * offset;
			var item = VotvItem.FromName( outId );
			if ( sync.IsValid() ) sync.RequestLooseOutput( VotvWorldSync.Pack( item ), pos, WorldRotation, Vector3.Up * 25f );
			else VotvPropCatalog.Spawn( outId, pos, WorldRotation, Vector3.Up * 25f );
		}

		VotvAudio.PlayNetworked( CraftSound, WorldPosition, .8f, 1f, 700f );
		system.Toast( $"Crafted: {string.Join( ", ", craftedNames )}" );
		VotvAdvancements.Record( Scene, "craft", 1 );
		if ( outputs.Any( o => o.Contains( "kerfur", StringComparison.OrdinalIgnoreCase ) ) )
			VotvAdvancements.Record( Scene, "getKerfur", 1 );
	}
}
