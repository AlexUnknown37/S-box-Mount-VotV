using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvAntibreatherDen : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's antibreatherSPawner_C (objects~antibreatherSPawner.kismet.txt, docs/antibreather-den.md): at night from day 3,
/// an unseen den may let an antibreather out; while one is out the rock plug over its nest is open. The host runs the
/// loops and syncs <see cref="RockOpen"/>/<see cref="CanPlay"/>; every peer applies the rock and plays its own ambience.
/// </summary>
[Title( "VotV Antibreather Den" ), Category( "Voices of the Void" ), Icon( "pest_control" )]
public sealed partial class VotvAntibreatherDen : Component
{
	const float Cm = UnrealSpace.Scale;
	const float EntryRadius = 1000 * Cm, MusicRadius = 500 * Cm;
	const string Ambience = "/Game/audio/ambience/locationAmbience_cave";

	/// <summary>blockRock (rocks_rock_L): hidden and non-solid while open.</summary>
	[Property] public GameObject Rock { get; set; }
	/// <summary>blockRock1 (abNest2), blockRock's child: SetVisibility(..., propagate) hides it too, but its collision is untouched.</summary>
	[Property] public GameObject Nest { get; set; }
	/// <summary>caveEntryCheck: sphere r=1000 cm over the cave mouth.</summary>
	[Property] public Vector3 EntryCenter { get; set; }
	/// <summary>musicTrigger: sphere r=500 cm at the den.</summary>
	[Property] public Vector3 MusicCenter { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool RockOpen { get; set; }
	/// <summary>@canPlay: an antibreather was out at the last block() check.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool CanPlay { get; set; }
#pragma warning restore CS0618

	// Host: @brether, the 10 s loop (BeginPlay jumps straight into it, 2722 -> 30) and the 5 s block() timer (2805).
	GameObject creature;
	TimeUntil nextTick, nextBlock = 5;
	// Host: caveEntryCheck 0.2 s after load (2858 -> 1992); load and a return from the caves keep it open 2 s for players to spawn or replicate.
	TimeUntil entryAt = .2f, entryUntil = 2;
	bool entryPending = true;

	// Every peer: the rock as applied, and the musicTrigger enabled 1 s after load (2727 -> 2152) with its DoOnce (2466-2542).
	bool? applied;
	TimeSince loaded;
	bool played, inMusic;

	protected override void OnStart() => loaded = 0;

	protected override void OnUpdate()
	{
		if ( Networking.IsHost ) HostUpdate();
		ApplyRock();
		UpdateAmbience();
	}

	static List<PlayerController> Players( Scene scene ) => VotvMannequin.Viewers( scene.GetAllComponents<PlayerController>() ).ToList();

	void HostUpdate()
	{
		if ( entryPending && entryAt <= 0 )
		{
			if ( Players( Scene ).Any( p => p.WorldPosition.Distance( EntryCenter ) <= EntryRadius ) ) { RockOpen = true; entryPending = false; }
			else if ( entryUntil <= 0 ) entryPending = false;
		}
		if ( nextBlock <= 0 ) { nextBlock = 5; Block(); }
		if ( nextTick <= 0 ) { nextTick = 10; Tick( false ); }
	}

	/// <summary>block() (3069-3321): open while an antibreather is out, re-seal once nobody is within 5000 cm.</summary>
	void Block()
	{
		if ( creature.IsValid() ) { CanPlay = true; RockOpen = true; return; }
		if ( Players( Scene ).Any( p => p.WorldPosition.Distance( WorldPosition ) <= 5000 * Cm ) ) return;
		RockOpen = false;
		CanPlay = false;
	}

	/// <summary>The 10 s loop body (30-1972). <paramref name="forced"/> skips the 10% roll only.</summary>
	string Tick( bool forced )
	{
		var clock = VotvDayNight.Find( Scene );
		var players = Players( Scene );
		if ( clock is null || players.Count == 0 ) return "no clock or players";
		// 81: NearlyEqual(sun_height, 0, 0.5).
		if ( !clock.IsNight )
		{
			// 277-701: by day, put it away once unseen with every player > 5000 cm from the den and > 2500 cm from it.
			// shortcut: the day pumpkin check (713-879, cencipede) is skipped, port it with the egg/centipede Easter egg.
			if ( !creature.IsValid() ) return "day, none out";
			var body = creature.WorldPosition + Vector3.Up * 44;
			if ( players.Any( p => VotvMannequin.Seen( Scene, p, body, creature ) ) ) return "day, creature seen";
			if ( players.Any( p => p.WorldPosition.Distance( WorldPosition ) <= 5000 * Cm || p.WorldPosition.Distance( creature.WorldPosition ) <= 2500 * Cm ) )
				return "day, a player is near";
			Despawn();
			return "day, despawned";
		}
		if ( creature.IsValid() ) return "night, already out";
		// 894: renderCheck_spawn.WasRecentlyRendered(0.2), here VotvMannequin's per-player seen test.
		if ( players.Any( p => VotvMannequin.Seen( Scene, p, WorldPosition, GameObject ) ) ) return "night, den seen";
		// 956-1383: a static-world trace 10000 cm from the den toward each camera must hit something (bIgnoreSelf: not its own rock or nest).
		foreach ( var p in players )
		{
			var toward = (p.EyePosition - WorldPosition).Normal;
			var trace = Scene.Trace.Ray( WorldPosition, WorldPosition + toward * (10000 * Cm) ).IgnoreDynamic().WithoutTags( "player", VotvNpcSync.NpcTag );
			if ( Rock.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( Rock );
			if ( Nest.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( Nest );
			var hit = trace.Run();
			if ( !hit.Hit ) return "night, den in the open";
		}
		// 1393: RandomBoolWithWeight(0.1). 1428 checkForFriend's result is unused.
		if ( !forced && Game.Random.Float() >= .1f ) return "night, roll failed";
		// shortcut: 1474 (0.2%) and 1518 (prop_food_pumpkin_C within 2000 cm) spawn the egg/centipede via cencipede(); here they
		// only skip the spawn, port wolfgangEggs_C/centipedeHead_C to finish it.
		if ( Game.Random.Float() < .002f ) return "night, cencipede roll (skipped)";
		if ( Scene.GetAllComponents<VotvPropMeta>().Any( m => m.ActorClass == "prop_food_pumpkin_C" && m.WorldPosition.Distance( WorldPosition ) <= 2000 * Cm ) )
			return "night, pumpkin near (cencipede skipped)";
		// 1739: timeZ.Z >= 3. timeZ.Z is saveSlot.savedtime.Z (daynightCycle 2506), which DayNumber mirrors from 0.
		if ( clock.DayNumber < 3 ) return $"night, day {clock.DayNumber} < 3";
		return Spawn() ? "night, spawned" : "night, spawn failed";
	}

	/// <summary>1836-1972: antibreather_C at the spawner's transform, kept as @brether.</summary>
	bool Spawn()
	{
		var npcs = Scene.GetAllComponents<VotvNpcSync>().FirstOrDefault();
		creature = npcs?.SpawnAntibreather( WorldPosition );
		return creature.IsValid();
	}

	void Despawn()
	{
		if ( creature.IsValid() ) creature.Destroy();
		creature = null;
	}

	void ApplyRock()
	{
		if ( applied == RockOpen ) return;
		applied = RockOpen;
		// 2079/3249 SetVisibility(propagate) on blockRock and its nest; 2113/3283 SetCollisionEnabled on blockRock only.
		foreach ( var part in new[] { Rock, Nest } )
			if ( part.IsValid() )
				foreach ( var r in part.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelf ) ) r.Enabled = !RockOpen;
		if ( Rock.IsValid() )
			foreach ( var c in Rock.Components.GetAll<Collider>( FindMode.EverythingInSelf ) ) c.Enabled = !RockOpen;
	}

	/// <summary>musicTrigger overlap (3333-3510): once per load, entering the den with an antibreather out plays the cave sting.</summary>
	void UpdateAmbience()
	{
		if ( loaded < 1 ) return;
		var local = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && p.Active && !p.IsProxy );
		// shortcut: the player's position against the sphere, not its capsule, fine for a 500 cm trigger.
		var inside = local.IsValid() && local.WorldPosition.Distance( MusicCenter ) <= MusicRadius;
		var entered = inside && !inMusic;
		inMusic = inside;
		if ( !entered || played || local.WorldPosition.Distance( EntryCenter ) <= EntryRadius || !CanPlay ) return;
		played = true;
		// PlaySound2D (2542).
		if ( VotvAudio.Play( Ambience, local.WorldPosition ) is { } handle )
		{
			handle.SpacialBlend = 0;
			handle.DistanceAttenuation = false;
			handle.OcclusionEnabled = false;
		}
	}

	/// <summary>
	/// A local player just came back from the caves. VotV reloads untitled_1 there, so BeginPlay runs again: the DoOnce
	/// resets, the musicTrigger waits 1 s, and caveEntryCheck is tested after 0.2 s.
	/// </summary>
	internal static void ReturnedFromCaves( Scene scene )
	{
		foreach ( var den in scene.GetAllComponents<VotvAntibreatherDen>() )
		{
			(den.played, den.inMusic, den.loaded) = (false, false, 0);
			den.RequestEntryCheck();
		}
	}

	[Rpc.Host]
	public void RequestEntryCheck()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvAntibreatherDen>()?.GetMethod( nameof( RequestEntryCheck ) );
		if ( method == null ) { if ( Networking.IsHost ) HostEntryCheck(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestEntryCheck ), TypeName = typeof( VotvAntibreatherDen ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostEntryCheck
		};
		__rpc_Wrapper( in wrapped );
#else
		HostEntryCheck();
#endif
	}

	// Harmless from anyone: it only opens the rock if a player really stands in caveEntryCheck within 2 s.
	void HostEntryCheck()
	{
		if ( !Networking.IsHost ) return;
		(entryPending, entryAt, entryUntil) = (true, .2f, 2f);
	}

	protected override void OnDestroy()
	{
		if ( Networking.IsHost ) Despawn();
	}

	/// <summary><c>votv_den [status|tick|spawn|despawn]</c>: host only. tick runs the 10 s loop without its 10% roll, then block().</summary>
	[ConCmd( "votv_den" )]
	public static void DenCommand( string action = "status" )
	{
		if ( !VotvDayNight.CanAdmin ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_den: host only." ); return; }
		var den = Game.ActiveScene?.GetAllComponents<VotvAntibreatherDen>().FirstOrDefault();
		if ( den is null ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_den: no antibreather den on this map." ); return; }
		var result = "status";
		switch ( (action ?? "").Trim().ToLowerInvariant() )
		{
			case "tick": result = den.Tick( true ); break;
			case "spawn": result = den.creature.IsValid() || den.Spawn() ? "spawned" : "spawn failed"; break;
			case "despawn": den.Despawn(); result = "despawned"; break;
		}
		if ( result != "status" ) den.Block();
		var clock = VotvDayNight.Find( den.Scene );
		Sandbox.Internal.GlobalGameNamespace.Log.Info( $"votv_den: {result}. Out={den.creature.IsValid()} RockOpen={den.RockOpen} CanPlay={den.CanPlay} "
			+ $"SunHeight={clock?.SunHeight:0.00} Night={clock?.IsNight} Day={clock?.DayNumber}" );
	}
}
