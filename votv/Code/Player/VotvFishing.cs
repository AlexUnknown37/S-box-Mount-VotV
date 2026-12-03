using System;

namespace Votv;

/// <summary>
/// VotV's fishing minigame: hold any fishing rod (<c>prop_fishrod</c>), press LMB aimed at water (lake, river, pond)
/// to cast a bobber and taut line; wait for the splash & bite tug, then press LMB to reel in a real VotV fish prop
/// (or occasional sunken junk/treasure) spawned directly into the world.
/// </summary>
sealed class VotvFishing( VotvPlayerSystem system )
{
	static readonly string[] FishCatchPool =
	{
		"fish_0", "fish_1", "fish_2", "fish_3", "fish_4", "fish_5", "fish_6",
		"fish_7", "fish_8", "fish_9", "shrimp_r", "fcan_p", "boot", "brick"
	};

	public bool Casting => bobber.IsValid();
	public bool Biting => biting;

	GameObject bobber, lineGo;
	LineRenderer line;
	Vector3 waterPoint;
	TimeUntil nextBite, biteEnds;
	bool biting;
	float castTime;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;

	public static bool IsRod( VotvItem item )
	{
		if ( item == null ) return false;
		var s = $"{item.PropId} {item.ActorClass} {item.DisplayName}".ToLowerInvariant();
		return s.Contains( "fishrod" ) || s.Contains( "fishing" );
	}

	public void Primary()
	{
		if ( !Player.IsValid() || !Scene.IsValid() ) return;
		if ( !Casting ) { Cast(); return; }
		Reel();
	}

	void Cast()
	{
		var eye = Player.EyePosition;
		var fwd = Player.EyeTransform.Forward;
		// Check for any WaterVolume box along the aim ray up to 520 inches (~13 m).
		Vector3? hitWater = null;
		var bestT = 520f;
		foreach ( var water in Scene.GetAllComponents<BoxCollider>() )
		{
			if ( !water.IsValid() || !water.IsTrigger || !water.GameObject.Name.Contains( "water", StringComparison.OrdinalIgnoreCase ) ) continue;
			var box = BBox.FromPositionAndSize( water.Center, water.Scale ).Transform( water.WorldTransform );
			for ( var d = 40f; d <= bestT; d += 18f )
			{
				var p = eye + fwd * d + Vector3.Down * (d * d * 0.0004f);
				if ( box.Contains( p ) )
				{
					hitWater = new Vector3( p.x, p.y, box.Maxs.z + 1f );
					bestT = d;
					break;
				}
			}
		}
		if ( hitWater is not { } spot )
		{
			system.Toast( "Aim at a lake, river, or pond to cast your line." );
			return;
		}

		waterPoint = spot;
		biting = false;
		castTime = 0f;
		nextBite = Random.Shared.Float( 5f, 15f );

		bobber = new GameObject( true, "VotV Fishing Bobber" ) { NetworkMode = NetworkMode.Never, WorldPosition = spot };
		var mr = bobber.AddComponent<ModelRenderer>();
		mr.Model = Model.Load( "models/dev/sphere.vmdl" );
		mr.Tint = new Color( .95f, .18f, .12f );
		bobber.LocalScale = Vector3.One * 0.08f;

		lineGo = new GameObject( true, "VotV Fishing Line" ) { NetworkMode = NetworkMode.Never };
		line = lineGo.AddComponent<LineRenderer>();
		line.UseVectorPoints = true;
		line.VectorPoints = new() { eye, spot };
		line.Width = 0.2f;
		line.Color = new Color( .85f, .9f, .95f, .75f );

		VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/wade_1", spot, .75f );
		system.Toast( "Line cast! Wait for a bite..." );
	}

	void Reel()
	{
		if ( biting )
		{
			// Pick a valid fish prop from the catalog, fallback to shrimp/burger if specific id absent.
			var cat = VotvPropCatalog.Catalog;
			var validFish = cat != null
				? cat.Props.Keys.Where( k => k.StartsWith( "fish", StringComparison.OrdinalIgnoreCase ) && !k.Contains( "rod" ) && !k.Contains( "bait" ) ).ToList()
				: new();
			var pick = validFish.Count > 0 ? validFish[Random.Shared.Next( validFish.Count )]
				: FishCatchPool[Random.Shared.Next( FishCatchPool.Length )];
			var item = VotvItem.FromName( pick );
			var toPlayer = (Player.EyePosition - waterPoint).Normal;
			var vel = toPlayer * 260f + Vector3.Up * 190f;
			var sync = VotvWorldSync.Find( Scene );
			if ( sync.IsValid() ) sync.RequestLooseOutput( VotvWorldSync.Pack( item ), waterPoint + Vector3.Up * 12f, Rotation.Random, vel );
			else VotvPropCatalog.Spawn( pick, waterPoint + Vector3.Up * 12f, Rotation.Random, vel );
			VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/wade_3", waterPoint, .9f );
			system.Toast( $"Caught: {item.DisplayName}!" );
			VotvAdvancements.Record( Scene, "fish", 1 );
		}
		else
		{
			VotvAudio.Play( "/Game/audio/effects/swing", Player.EyePosition, .45f );
			system.Toast( "Reeled in empty." );
		}
		Cancel();
	}

	public void Cancel()
	{
		biting = false;
		if ( bobber.IsValid() ) bobber.Destroy();
		if ( lineGo.IsValid() ) lineGo.Destroy();
		bobber = lineGo = null;
		line = null;
	}

	public void Update()
	{
		if ( !Casting ) return;
		if ( !Player.IsValid() || !system.IsVotvMode || !IsRod( system.Inventory.Equipped ) || Player.WorldPosition.Distance( waterPoint ) > 700f )
		{
			Cancel();
			return;
		}
		castTime += Time.Delta;
		if ( !biting && nextBite <= 0f )
		{
			biting = true;
			biteEnds = 3.2f;
			VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/wade_2", waterPoint, .95f );
			system.Toast( "BITE! Press LMB to reel it in!" );
		}
		else if ( biting && biteEnds <= 0f )
		{
			biting = false;
			nextBite = Random.Shared.Float( 6f, 14f );
			system.Toast( "It got away... waiting for another bite." );
		}

		var bob = biting ? -4.5f + MathF.Sin( castTime * 28f ) * 2.5f : MathF.Sin( castTime * 3f ) * 1.2f;
		bobber.WorldPosition = waterPoint + Vector3.Up * bob;
		if ( line.IsValid() )
		{
			var tip = Player.EyePosition + Player.EyeTransform.Forward * 38f + Player.EyeTransform.Right * 12f + Vector3.Up * 4f;
			line.VectorPoints[0] = tip;
			line.VectorPoints[1] = bobber.WorldPosition;
		}
	}
}
