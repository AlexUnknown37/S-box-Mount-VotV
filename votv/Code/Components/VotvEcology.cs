using System;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
// The client DLL build doesn't run s&box's source generator, so tick subscription is declared by hand (see VotvCaveGenerator).
public sealed partial class VotvEcology : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// The forest's own life, run by the host: wild mushrooms grow on the terrain and pinecones and sticks drop out of the pines
/// near players, as real networked pak props (so anyone can pick them up, collect and eat them).
/// </summary>
/// <remarks>
/// From the pak. mushroomMaster_C (one in untitled_1) picks a list_shrooms row by weight every 15 s, traces the ground within
/// 200 m of the player and grows the row's prop if the surface's physical material is in spawnSurface (lifespan 1800 s).
/// pineconeSpawner_C ticks every 0.75-1.25 x 20 s, traces a pine (physmat wood) 5-100 m from the camera and spawns
/// pinec_1 / pinec_0 / stick at weights 50 / 10 / 50 there (lifespan 600 s; its 1% night crystals are left out).
/// Here both work closer to players and faster, so the forest visibly changes around them. Rows that grow on walls or
/// mesh surfaces (treecap, sponge, concrete toilets, rock walls) are skipped: only the terrain's layers are known.
/// </remarks>
[Title( "VotV Ecology" ), Category( "Voices of the Void" ), Icon( "park" )]
public sealed partial class VotvEcology : Component
{
	[Property] public int MaxMushrooms { get; set; } = 60;
	[Property] public int MaxPinecones { get; set; } = 40;
	/// <summary>Seconds between mushroom attempts once the forest is populated.</summary>
	[Property] public float MushroomInterval { get; set; } = 8f;
	/// <summary>pineconeSpawner_C's "time": a drop per player every 0.75-1.25 times this.</summary>
	[Property] public float PineconeInterval { get; set; } = 20f;
	/// <summary>Mushrooms grow this close (inches) to a player.</summary>
	[Property] public float MushroomRadius { get; set; } = 1500f;
	/// <summary>Pinecones drop from pines this close (inches) to a player.</summary>
	[Property] public float PineconeRadius { get; set; } = 1200f;
	/// <summary>Mushrooms placed in a burst as soon as a player is in the world.</summary>
	[Property] public int InitialMushrooms { get; set; } = 25;

	const float MushroomLife = 1800, PineconeLife = 600;
	const string PakShrooms = "VotV/Content/main/datatables/list_shrooms";
	static readonly (string Id, float Weight)[] Drops = { ("pinec_1", 50), ("pinec_0", 10), ("stick", 50) };
	/// <summary>Each landscape layer's PhysMaterial, from untitled_1_sharedassets/*_LayerInfo.</summary>
	static readonly Dictionary<string, string> LayerSurface = new( StringComparer.OrdinalIgnoreCase )
	{
		["grass"] = "grass", ["dirt"] = "dirt", ["gravel"] = "gravel", ["sand"] = "dirt", ["rock"] = "concrete",
	};

	sealed record Shroom( string Prop, float Weight, string[] Surfaces, bool NearWood );

	sealed class Grown
	{
		public GameObject Prop;
		public Vector3 Origin;
		public TimeSince Age;
		public float Life;
	}

	static VotvMount Mount => Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;

	List<Shroom> _shrooms;
	List<Vector3> _trees;
	readonly List<Grown> _mushrooms = new(), _cones = new();
	TimeUntil _nextMushroom, _nextCone, _nextTreeScan;
	int _initialLeft = -1;
	TimeUntil _initialEnds;
	readonly Random _random = new();

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		var players = Scene.GetAllComponents<PlayerController>().Where( p => p.IsValid() ).Select( p => p.WorldPosition ).ToList();
		if ( players.Count == 0 ) return;
		_shrooms ??= ReadShrooms();
		// Pine-less maps would rescan every frame; instance sets may still be streaming in, so retry now and then instead.
		if ( _trees is not { Count: > 0 } && _nextTreeScan <= 0 ) (_trees, _nextTreeScan) = (Trees(), 5);

		Tend( _mushrooms, players, settled: true );
		Tend( _cones, players, settled: false );

		if ( _initialLeft < 0 ) (_initialLeft, _initialEnds) = (InitialMushrooms, 60);
		if ( _initialLeft > 0 && _initialEnds > 0 )
		{
			// A few tries a frame until the forest floor has its first mushrooms (the terrain layers may still be loading)
			for ( var i = 0; i < 6 && _initialLeft > 0; i++ )
				if ( GrowMushroom( players ) ) _initialLeft--;
		}
		else if ( _nextMushroom <= 0 )
		{
			_nextMushroom = MushroomInterval;
			for ( var i = 0; i < 8 && !GrowMushroom( players ); i++ ) { }
		}

		if ( _nextCone <= 0 )
		{
			_nextCone = PineconeInterval * (0.75f + 0.5f * _random.NextSingle());
			foreach ( var player in players ) DropCone( player );
		}
	}

	/// <summary>Forgets props that were collected, destroyed or moved, and removes expired ones nobody is near.</summary>
	void Tend( List<Grown> list, List<Vector3> players, bool settled )
	{
		for ( var i = list.Count - 1; i >= 0; i-- )
		{
			var g = list[i];
			// A collected prop is hidden; a mushroom that moved was picked or kicked: it's the players' now
			var taken = g.Prop.IsValid() && (!g.Prop.Active || (settled && g.Prop.WorldPosition.Distance( g.Origin ) > 40));
			if ( !g.Prop.IsValid() || taken )
			{
				// prop_food_mushroom playerGrabbed (242): a still-planted mushroom grabbed counts toward 'funguy' (1000). Collected
				// or moved stands in for the grab; the port's grab is the player's own, so the host only sees it leave the ground.
				if ( taken && settled ) VotvAdvancements.Record( Scene, "funguy" );
				list.RemoveAt( i );
				continue;
			}
			if ( g.Age < g.Life ) continue;
			var body = g.Prop.GetComponent<Rigidbody>();
			if ( players.Any( p => p.Distance( g.Prop.WorldPosition ) < 400 ) || (body.IsValid() && !body.Sleeping) ) { g.Life += 60; continue; }
			g.Prop.Destroy();
			list.RemoveAt( i );
		}
	}

	bool GrowMushroom( List<Vector3> players )
	{
		if ( _shrooms.Count == 0 || _mushrooms.Count >= MaxMushrooms ) return false;
		var player = players[_random.Next( players.Count )];
		var angle = _random.NextSingle() * MathF.Tau;
		var distance = 150f + _random.NextSingle() * (MushroomRadius - 150f);
		var top = player + new Vector3( MathF.Cos( angle ) * distance, MathF.Sin( angle ) * distance, 600 );
		var trace = Scene.Trace.Ray( top, top - Vector3.Up * 2400 ).WithoutTags( "trigger", "water", "player" ).Run();
		// Only open terrain: a roof, floor, rock or prop in the way means the ray didn't reach the forest floor
		if ( !trace.Hit || trace.Normal.z < 0.8f || trace.GameObject?.Name.StartsWith( "Landscape ", StringComparison.Ordinal ) != true ) return false;
		if ( VotvGrass.InWater( Scene, trace.HitPosition ) ) return false;
		if ( VotvGrass.GroundLayer( Scene, trace.HitPosition ) is not { } layer || !LayerSurface.TryGetValue( layer, out var surface ) ) return false;

		var nearWood = NearTree( trace.HitPosition, 250f );
		var rows = _shrooms.Where( s => s.Surfaces.Contains( surface, StringComparer.OrdinalIgnoreCase ) && (!s.NearWood || nearWood) ).ToList();
		if ( Pick( rows.Select( r => r.Weight ).ToList() ) is not { } index ) return false;

		var tilt = (_random.NextSingle() - 0.5f) * 20f;
		var rotation = Rotation.From( tilt, _random.NextSingle() * 360f, tilt );
		var prop = VotvPropCatalog.Spawn( rows[index].Prop, trace.HitPosition + trace.Normal, rotation, Vector3.Zero );
		if ( !prop.IsValid() ) return false;
		SitOnGround( prop, trace.HitPosition );
		_mushrooms.Add( new Grown { Prop = prop, Origin = prop.WorldPosition, Age = 0, Life = MushroomLife } );
		return true;
	}

	void DropCone( Vector3 player )
	{
		if ( _cones.Count >= MaxPinecones || _trees.Count == 0 ) return;
		var near = _trees.Where( t => t.WithZ( player.z ).Distance( player ) < PineconeRadius ).ToList();
		if ( near.Count == 0 ) return;
		var tree = near[_random.Next( near.Count )];
		var angle = _random.NextSingle() * MathF.Tau;
		var reach = 60f + _random.NextSingle() * 80f;
		var from = tree + new Vector3( MathF.Cos( angle ) * reach, MathF.Sin( angle ) * reach, 250f + _random.NextSingle() * 150f );
		var id = Drops[Pick( Drops.Select( d => d.Weight ).ToList() ) ?? 0].Id;
		var prop = VotvPropCatalog.Spawn( id, from, Rotation.Random, new Vector3( _random.NextSingle() - 0.5f, _random.NextSingle() - 0.5f, 0 ) * 40f );
		if ( !prop.IsValid() ) return;
		if ( prop.GetComponent<Rigidbody>() is { } body ) VotvPhysicsAudio.Attach( body );
		VotvAudio.PlayNetworked( $"/Game/audio/newsounds/effects/leavesRustle-{_random.Next( 1, 14 ):00}", from, 0.6f, 0.9f + _random.NextSingle() * 0.2f, 900f );
		_cones.Add( new Grown { Prop = prop, Origin = from, Age = 0, Life = PineconeLife } );
	}

	/// <summary>Lifts a freshly grown prop so its model's base rests on the ground instead of in it.</summary>
	static void SitOnGround( GameObject prop, Vector3 ground )
	{
		if ( prop.GetComponent<ModelRenderer>() is not { Model: { IsError: false } model } ) return;
		var lift = -model.Bounds.Mins.z * prop.WorldScale.z;
		if ( lift > 0 ) prop.WorldPosition = ground + Vector3.Up * lift;
		if ( prop.GetComponent<Rigidbody>() is { } body ) body.Sleeping = true;
	}

	int? Pick( List<float> weights )
	{
		var total = weights.Sum();
		if ( total <= 0 ) return null;
		var roll = _random.NextSingle() * total;
		for ( var i = 0; i < weights.Count; i++ )
			if ( (roll -= weights[i]) < 0 ) return i;
		return weights.Count - 1;
	}

	bool NearTree( Vector3 point, float radius ) => _trees.Any( t => t.WithZ( point.z ).Distance( point ) < radius );

	/// <summary>Trunk bases of the map's instanced pines (pine2_summer: 32,638 in untitled_1).</summary>
	List<Vector3> Trees() => VotvInstances.Live
		.Where( s => s.Scene == Scene && (s.Model?.ResourcePath ?? s.Model?.Name ?? "").Contains( "pine", StringComparison.OrdinalIgnoreCase ) )
		.SelectMany( s => s.Instances.Select( t => t.Position ) ).ToList();

	/// <summary>list_shrooms rows that grow on open ground: weight, prop id, spawnSurface physmats; wall growers left out.</summary>
	static List<Shroom> ReadShrooms()
	{
		var rows = new List<Shroom>();
		if ( Mount?.Pak is null ) return rows;
		try
		{
			var pkg = Mount.Open( PakShrooms );
			var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidDataException( "no DataTable" ) );
			PropertyReader.ReadTagged( pkg, r );
			PropertyReader.SkipObjectGuid( r );
			for ( var count = r.I32(); count > 0; count-- )
			{
				pkg.Name( r );
				var row = PropertyReader.ReadTagged( pkg, r );
				T Field<T>( string prefix, T fallback ) => row.FirstOrDefault( kv => kv.Key.StartsWith( prefix, StringComparison.Ordinal ) ).Value is T v ? v : fallback;
				var prop = Field<string>( "prop_", null );
				if ( string.IsNullOrEmpty( prop ) || Field( "spawnOnWallOnly_", false ) ) continue;
				var walls = Field<List<object>>( "useWallSpawn_", new() ).OfType<ObjectRef>().Select( o => pkg.ObjectName( o.Index ) ).ToList();
				// spawnWallOnly grows on the ground beside a wall of useWallSpawn: only "beside a tree" (wood) is known here
				var wallOnly = Field( "spawnWallOnly_", false );
				if ( wallOnly && !walls.Contains( "wood", StringComparer.OrdinalIgnoreCase ) ) continue;
				var surfaces = Field<List<object>>( "spawnSurface_", new() ).OfType<ObjectRef>().Select( o => pkg.ObjectName( o.Index ) ).Where( n => n is not null ).ToArray();
				rows.Add( new Shroom( prop, Field( "weight_", 0f ), surfaces, wallOnly ) );
			}
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV ecology: couldn't read list_shrooms: {ex.Message}" );
		}
		return rows;
	}
}
