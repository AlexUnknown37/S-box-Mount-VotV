using System;

namespace Votv;

/// <summary>
/// Real VotV impact sounds for a prop or hinged door that's in play. Attached lazily (grabbed, dropped, spawned, knocked),
/// so the map's sleeping props carry nothing; it has no per-frame work. Whoever simulates the body plays for everyone.
/// shortcut: collision events only, so a door stopped purely by its joint limit is silent; watch its angular velocity if needed.
/// </summary>
[Title( "VotV Physics Audio" ), Category( "Voices of the Void" ), Icon( "volume_up" )]
public sealed class VotvPhysicsAudio : Component, Component.ICollisionListener
{
	/// <summary>Closing speeds in in/s: quieter than the first is silent, the second is full volume.</summary>
	const float MinSpeed = 45, FullSpeed = 350, Interval = .15f;

	TimeSince _sinceSound = 1;
	TimeSince _sinceImpact = 1;
	string[] _sounds;

	public static void Attach( Rigidbody body )
	{
		// The ATV has its own audio, and ragdolls aren't props.
		if ( !body.IsValid() || body.GameObject.GetComponentInParent<VotvAtv>().IsValid()
			|| body.GameObject.GetComponentInParent<PlayerController>().IsValid() ) return;
		body.GameObject.GetOrAddComponent<VotvPhysicsAudio>();
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( Networking.IsHost && GetComponent<VotvPropMeta>().IsValid() && !GetComponent<VotvBreakable>().IsValid() )
			VotvBreakable.ProcessImpact( collision, null, ref _sinceImpact );
		var speed = MathF.Abs( collision.Contact.NormalSpeed );
		if ( IsProxy || !(speed >= MinSpeed) || _sinceSound < Interval ) return;
		// Bumping into whoever carries it isn't an impact.
		var other = collision.Other.GameObject;
		if ( other.IsValid() && other.GetComponentInParent<PlayerController>().IsValid() ) return;
		_sinceSound = 0;
		_sounds ??= Choose();
		var sound = _sounds[Random.Shared.Next( _sounds.Length )];
		var hard = Math.Clamp( (speed - MinSpeed) / (FullSpeed - MinSpeed), 0, 1 );
		var volume = .25f + .75f * hard;
		var pitch = Random.Shared.Float( .93f, 1.07f );
		// A body that isn't networked is simulated separately on every machine, so each hears only its own.
		if ( GameObject.Network.Active ) VotvAudio.PlayNetworked( sound, collision.Contact.Point, volume, pitch, 900 );
		else VotvAudio.Play( sound, collision.Contact.Point, volume, pitch, 900 );
	}

	string[] Choose()
	{
		var meta = GetComponent<VotvPropMeta>();
		var door = VotvInventory.IsHinged( GameObject );
		// A door leaf is often just "door"; the machine it hangs on says what it's made of.
		var parent = door && GameObject.Parent is { } p && p is not Sandbox.Scene ? p.Name : null;
		return VotvImpactSounds.Pick( door, VotvInventory.ModelOf( GameObject )?.ResourcePath, meta?.PropId, meta?.ActorClass,
			GameObject.Name, parent );
	}
}

/// <summary>Which pak impact SoundWaves (/Game/audio/effects/physics/impact) a prop's names suggest. Engine-free.</summary>
internal static class VotvImpactSounds
{
	const string Root = "/Game/audio/effects/physics/impact/";

	static string[] Set( string prefix, int first, int last )
		=> Enumerable.Range( first, last - first + 1 ).Select( i => Root + prefix + i ).ToArray();

	static readonly string[] MetalHollow = Set( "impact_metalHollow-0", 1, 3 ), MetalSheet = Set( "impact_metalSheet-0", 1, 4 ),
		Plastic = Set( "impact_plastic_000", 1, 4 ), Metal = Set( "impact_metal_000", 1, 3 ), Generic = Set( "impact_doohickey-0", 1, 3 ),
		WoodDoor = Set( "doorImpact_", 0, 2 ),
		// What crematorDoorBang_cue mixes.
		CrematorDoor = Set( "metal_heavy_impact_", 0, 2 ).Append( "/Game/audio/effects/crematorDoorClose" ).ToArray();

	/// <summary>The first row with a word in any name wins, so specific words come before the ones they contain.</summary>
	static readonly (string[] Words, string[] Sounds)[] Rows =
	{
		(W( "gascan", "gas_can", "gas can", "fuelcan", "fueltank", "propane", "fireext", "extinguisher" ), MetalHollow),
		(W( "plasticbarrel" ), Set( "impact_plasticBarrel-0", 1, 4 )),
		(W( "barrel" ), Set( "impact_barrel_000", 1, 3 )),
		(W( "paintcan", "paint_can", "paintbucket" ), Set( "impact_paintcan-0", 1, 3 )),
		(W( "cardboard", "cardbbox", "cbox", "orderbox", "pizzabox" ), Set( "impact_cardboard-0", 1, 7 )),
		(W( "paper", "clipboard", "book", "document", "poster", "toiletroll", "prop_note" ), Set( "impact_paper_000", 1, 4 )),
		(W( "floppy", "prop_drive", "/drive" ), Set( "impact_drive_000", 1, 3 )),
		(W( "batter", "accumulator" ), Set( "impact_batt_000", 1, 4 )),
		(W( "soda", "beercan", "tincan", "canned", "_can" ), Set( "impact_can_", 0, 2 )),
		(W( "bottle", "beer", "wine" ), Set( "impact_bottle-", 1, 3 )),
		(W( "glass", "vase", "mirror", "bulb", "jar_", "_jar" ), Set( "glass_impact_", 0, 2 )),
		(W( "teacup", "coffeecup", "_cup", "/cup", "mug" ), Set( "impact_cup_000", 1, 4 )),
		(W( "bag", "backpack", "pillow", "plush", "cloth", "mattress" ), Set( "impact_bag_", 1, 4 )),
		(W( "flesh", "meat", "corpse", "gore", "ragdoll" ), Set( "flesh_impact_", 1, 4 )),
		(W( "food", "mre", "burger", "bread", "pizza", "banana", "apple", "potato", "mushroom", "pumpkin", "cheese", "donut" ), Set( "impact_food_000", 1, 3 )),
		(W( "rubber", "tire", "tyre", "wheel" ), Set( "impact_rubber_000", 1, 3 )),
		(W( "rock", "stone", "coal", "ironore" ), Set( "impact_rock-0", 1, 6 )),
		(W( "brick", "concrete", "cinder" ), Set( "impact_concrete_000", 1, 3 )),
		(W( "dirt", "soil" ), Set( "dirt_impact_", 0, 3 )),
		(W( "plastic", "toilet", "keyboard", "kerfur", "cooler", "monitor" ), Plastic),
		(W( "locker", "sheet", "vent", "panel" ), MetalSheet),
		(W( "crate", "wbox", "woodbox", "wood_box", "pallet" ), Set( "impact_crate-0", 1, 5 )),
		(W( "metal", "steel", "toolbox" ), Metal),
		(W( "wood", "plank", "table", "chair", "desk", "drawer", "cabinet", "cupboard", "shelf", "stool", "bench" ), Set( "impact_wood_000", 1, 3 )),
		(W( "wrench", "crowbar", "hammer", "shovel", "hook", "screw", "nail", "tool", "module", "keycard", "gear", "bolt", "knife" ), Set( "impact_smallMetal-0", 1, 3 )),
		(W( "cremator", "microwave", "fridge", "iron", "pipe", "radio", "generator", "server", "computer", "trashcan" ), Metal),
	};

	static string[] W( params string[] words ) => words;

	static bool Has( string[] names, params string[] words )
		=> names.Any( n => n != null && words.Any( w => n.Contains( w, StringComparison.OrdinalIgnoreCase ) ) );

	public static string[] Pick( bool hingedDoor, params string[] names )
	{
		if ( hingedDoor )
			return Has( names, "cremator" ) ? CrematorDoor
				: Has( names, "toilet" ) ? Plastic
				: Has( names, "microwave", "fridge", "locker", "metal", "safe", "transformer", "vent" ) ? MetalSheet
				: WoodDoor;
		foreach ( var (words, sounds) in Rows )
			if ( Has( names, words ) ) return sounds;
		return Generic;
	}

	/// <summary>Every path the table can play, for checking against the pak.</summary>
	public static IEnumerable<string> All()
		=> Rows.SelectMany( r => r.Sounds ).Concat( CrematorDoor ).Concat( WoodDoor ).Concat( MetalSheet ).Concat( Generic ).Distinct();
}
