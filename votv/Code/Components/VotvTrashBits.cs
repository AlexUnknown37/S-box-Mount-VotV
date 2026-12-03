using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvTrasher : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's trashBitsPile_C junk heap: a walk-through mesh you pull loose trash out of. Its two enum_trashType types
/// (0 empty, 1 plastic, 2 paper, 3 metal, 4 rubber, 5 elec, 6 glass, 7 wood, 8 organic) each hold a few items; every
/// grab (playerGrabbed → getTrashProp → trashToProp) spawns one random list_props id of a type, and the heap goes
/// once both are empty. Counts live on the host; every machine rolls the same ones from the actor's key.
/// </summary>
[Title( "VotV Trash Heap" ), Category( "Voices of the Void" ), Icon( "delete_sweep" )]
public sealed partial class VotvTrashBits : Component
{
	[Property] public int TypeA { get; set; }
	[Property] public int TypeB { get; set; }
	/// <summary>Stored @amountA / @amountB (0 = roll at BeginPlay, as VotV does).</summary>
	[Property] public int AmountA { get; set; }
	[Property] public int AmountB { get; set; }
	/// <summary>The actor's @key, seeding the rolls.</summary>
	[Property] public string Key { get; set; }

	int leftA, leftB;
	Random random;

	/// <summary>trashToProp, verbatim per type (the plastic list repeats g_bottle_1, as VotV's does).</summary>
	internal static readonly string[][] TrashToProp =
	{
		Array.Empty<string>(),
		new[] { "g2_plastic_0", "g2_plastic_1", "g2_plastic_2", "g2_plastic_3", "g2_plastic_4", "g2_plastic_5", "g2_plastic_6", "g_bottle_0", "g_bottle_1", "g_bottle_1",
			"g3_bottle_0", "g3_bottle_1", "g3_bottle_2", "g3_bottle_3", "g3_bag_0", "g3_bag_1", "g3_bag_2", "g3_bag_3", "g3_bag_4", "g3_bag_5", "g3_bag_6" },
		new[] { "g_paper_0", "g_paper_1", "g_paper_2", "g2_paper_0", "g2_paper_1", "g2_paper_2", "g2_paper_3", "g2_paper_4", "g2_paper_5", "g2_paper_6",
			"g3_cardb_0", "g3_cardb_1", "g2_paper_7", "g2_paper_8", "g2_paper_9" },
		new[] { "d_metal_0", "d_metal_1", "d_metal_2", "d_metal_3", "d_metal_4", "g2_metal_0", "g2_metal_1", "g2_metal_2", "g2_metal_3", "g2_metal_4",
			"g3_can_0", "g3_tcan_0", "g3_tcan_1", "g2_metal_5", "g2_metal_6" },
		new[] { "g4_rubber_0", "g4_rubber_1", "g4_rubber_2", "g4_rubber_3", "g4_rubber_4", "g4_rubber_5", "g4_rubber_6", "g4_rubber_7" },
		new[] { "trElec_0", "trElec_1", "trElec_2", "trElec_3", "trElec_4", "trElec_5" },
		new[] { "g5_glass_0", "g5_glass_1", "g5_glass_2", "g5_glass_3" },
		new[] { "trWood_0", "trWood_1", "trWood_2", "trWood_3" },
		new[] { "banana_p", "g4_organic_0", "g4_organic_1", "g4_organic_2", "g4_organic_3", "g4_organic_4" },
	};

	internal static readonly string[] TypeNames = { "empty", "plastic", "paper", "metal", "rubber", "electronics", "glass", "wood", "organic" };

	/// <summary>A process-independent string hash (string.GetHashCode is randomized per run), so machines agree.</summary>
	internal static int Seed( string key )
	{
		var hash = 2166136261u;
		foreach ( var c in key ?? "" ) hash = (hash ^ c) * 16777619u;
		return (int)(hash & 0x7fffffff);
	}

	protected override void OnStart()
	{
		random = new Random( Seed( Key ) );
		int Roll( int type, int other ) => type == 0 ? 0 : other == 0 ? random.Next( 3, 7 ) : random.Next( 2, 4 );
		// ExecuteUbergraph BeginPlay @9899..10518: the type without a partner holds 3-6, two types 2-3 each.
		leftA = AmountA > 0 ? AmountA : Roll( TypeA, TypeB );
		leftB = AmountB > 0 ? AmountB : Roll( TypeB, TypeA );
		VotvShared.PullTrashHeap = ( go, player ) =>
		{
			if ( go?.GetComponentInParent<VotvTrashBits>() is not { } heap ) return false;
			heap.RequestPull();
			return true;
		};
	}

	/// <summary>Asks the host for one item out of this heap, put in front of the calling player.</summary>
	[Rpc.Host]
	public void RequestPull()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvTrashBits>()?.GetMethod( nameof( RequestPull ) );
		if ( method == null ) { if ( Networking.IsHost ) HostPull(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestPull ), TypeName = typeof( VotvTrashBits ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostPull
		};
		__rpc_Wrapper( in wrapped );
#else
		HostPull();
#endif
	}

	void HostPull()
	{
		if ( !Networking.IsHost || VotvRpcGuard.Caller( Scene ) is not { } player || player.WorldPosition.Distance( WorldPosition ) > 250 ) return;
		var id = Take();
		if ( id is not null )
		{
			// In front of the player's eyes, short of any wall (VotV puts it straight into the hand).
			var eye = player.EyePosition;
			var forward = player.EyeAngles.Forward;
			var trace = Scene.Trace.Ray( eye, eye + forward * 28 ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger", "water" ).Run();
			var at = trace.Hit ? trace.HitPosition - forward * 6 : trace.EndPosition;
			VotvShared.SpawnCatalogProp?.Invoke( id, at, Rotation.FromYaw( random.Next( 0, 360 ) ), Vector3.Zero );
			VotvAudio.PlayNetworked( "garbage_drop", WorldPosition, .7f );
		}
		if ( leftA <= 0 && leftB <= 0 ) GameObject.Destroy();
	}

	/// <summary>getTrashProp: a coin flip between the two types, falling back to whichever still holds items; null when empty.</summary>
	string Take()
	{
		var useA = leftA > 0 && TypeA != 0 && (leftB <= 0 || TypeB == 0 || random.Next( 2 ) == 0);
		var useB = !useA && leftB > 0 && TypeB != 0;
		if ( !useA && !useB ) return null;
		if ( useA ) leftA--; else leftB--;
		return Pick( useA ? TypeA : TypeB, random );
	}

	internal static string Pick( int type, Random random ) =>
		type > 0 && type < TrashToProp.Length ? TrashToProp[type][random.Next( TrashToProp[type].Length )] : null;
}

/// <summary>
/// VotV's trasher_C: at BeginPlay it scatters @amount random trash props of its enabled kinds (spawn_*) within ±50 cm,
/// randomly turned, at RandomUnitVector·@force. Host only, once per scene.
/// </summary>
[Title( "VotV Trasher" ), Category( "Voices of the Void" ), Icon( "delete_sweep" )]
public sealed partial class VotvTrasher : Component
{
	[Property] public int Amount { get; set; } = 10;
	/// <summary>Launch speed, cm/s.</summary>
	[Property] public float Force { get; set; }
	/// <summary>spawn_* kinds left on: paper, plastic, wood, rubber, glass, elec, metal, bags, oraganics, cardboard, smallPaper.</summary>
	[Property] public List<string> Kinds { get; set; } = new();

	// shortcut: VotV draws from weighted list_* maps per kind (not extracted); these are trashToProp's per-type ids, uniform.
	static readonly Dictionary<string, string[]> KindLists = new( StringComparer.OrdinalIgnoreCase )
	{
		["paper"] = new[] { "g2_paper_0", "g2_paper_1", "g2_paper_2", "g2_paper_3", "g2_paper_4", "g2_paper_5", "g2_paper_6", "g2_paper_7", "g2_paper_8", "g2_paper_9" },
		["smallPaper"] = new[] { "g_paper_0", "g_paper_1", "g_paper_2" },
		["cardboard"] = new[] { "g3_cardb_0", "g3_cardb_1" },
		["plastic"] = new[] { "g2_plastic_0", "g2_plastic_1", "g2_plastic_2", "g2_plastic_3", "g2_plastic_4", "g2_plastic_5", "g2_plastic_6", "g_bottle_0", "g_bottle_1",
			"g3_bottle_0", "g3_bottle_1", "g3_bottle_2", "g3_bottle_3" },
		["bags"] = new[] { "g3_bag_0", "g3_bag_1", "g3_bag_2", "g3_bag_3", "g3_bag_4", "g3_bag_5", "g3_bag_6" },
		["metal"] = VotvTrashBits.TrashToProp[3],
		["rubber"] = VotvTrashBits.TrashToProp[4],
		["elec"] = VotvTrashBits.TrashToProp[5],
		["glass"] = VotvTrashBits.TrashToProp[6],
		["wood"] = VotvTrashBits.TrashToProp[7],
		["oraganics"] = VotvTrashBits.TrashToProp[8],
	};

	bool done;

	protected override void OnUpdate()
	{
		if ( done || !Networking.IsHost || VotvShared.SpawnCatalogProp is null ) return;
		done = true;
		var lists = Kinds.Select( k => KindLists.GetValueOrDefault( k ) ).Where( l => l is not null ).ToList();
		if ( lists.Count == 0 ) return;
		var random = new Random( VotvTrashBits.Seed( GameObject.Name ) );
		var spread = 50 * UnrealSpace.Scale;
		for ( var i = 0; i < Amount; i++ )
		{
			var list = lists[random.Next( lists.Count )];
			var offset = new Vector3( (float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1), 0 ) * spread;
			var start = WorldPosition + offset;
			// Settled on the ground under the scatter point instead of left floating or buried.
			var ground = Scene.Trace.Ray( start + Vector3.Up * 40, start + Vector3.Down * 200 ).WithoutTags( "trigger", "water", "player" ).Run();
			var at = (ground.Hit ? ground.HitPosition : start) + Vector3.Up * (4 + i % 5 * 2);
			var direction = new Vector3( (float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1), (float)random.NextDouble() ).Normal;
			var rotation = Rotation.From( random.Next( 0, 360 ), random.Next( 0, 360 ), random.Next( 0, 360 ) );
			VotvShared.SpawnCatalogProp( list[random.Next( list.Length )], at, rotation, direction * Force * UnrealSpace.Scale );
		}
	}
}
