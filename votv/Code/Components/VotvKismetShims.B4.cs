using System;
using System.Globalization;
using Votv.Unreal;
using static Votv.Unreal.KismetVm;

namespace Votv;

// Batch 4 (world queries, decals and dynamic materials, procedural state), host side: object-type traces and overlaps against
// the scene, dynamic material parameters on the components that use them (grime decals fade on every peer), one-shot
// emitters, player moves, and the isExhausted / launchServerMinigame bridges.
static partial class VotvKismet
{
	static readonly Dictionary<GameObject, KObject> WorldObjects = new();

	/// <summary>
	/// What a scene object is to a VM query: its actor (a player, a translated actor, a hand-port prop, or a stand-in for
	/// level geometry), the component it is (a translated actor's bound one), and its UE object type.
	/// </summary>
	// shortcut: object types are read from s&box tags and components: players Pawn, props PhysicsBody, "trigger"-tagged colliders VotV's trigger channel, translated actors their component's type, everything else WorldStatic; VotV's water, fire and vehicle channels have no s&box counterpart
	static (KObject Actor, KObject Component, int Channel) Classify( GameObject go, bool trigger )
	{
		if ( go.GetComponentInParent<PlayerController>() is { } pc ) return (PlayerProxy( pc ), null, 2);
		if ( go.GetComponentInParent<VotvBlueprintActor>() is { Instance: { } inst } a )
		{
			var comp = a.VarOf( go ) is { } v ? inst.Vars.GetValueOrDefault( v ) as KObject : null;
			return (inst, comp, comp != null ? KismetLib.ObjectChannel( comp ) : 1);
		}
		if ( go.GetComponentInParent<VotvPropMeta>() is { } meta ) return (PropProxy( meta ), null, 5);
		if ( !WorldObjects.TryGetValue( go, out var o ) )
			WorldObjects[go] = o = new KObject { Name = go.Name, ClassName = "StaticMeshActor", Also = new[] { "Actor", "Object" }, Pose = () => go.IsValid() ? UeTransform( go.WorldTransform ) : KismetLib.IdentityTransform() };
		return (o, null, trigger ? 15 : 0);
	}

	/// <summary>Host TraceHook: Line/SphereTraceSingleForObjects against the scene, the nearest hit whose actor is on an asked channel and not ignored.</summary>
	static PropertyBag SceneTrace( float[] start, float[] end, float radius, HashSet<int> channels, ICollection<KObject> ignore )
	{
		if ( _scene is null || channels.Count == 0 ) return null;
		var (a, b) = (UnrealSpace.Point( start ), UnrealSpace.Point( end ));
		var trace = radius > 0 ? _scene.Trace.Sphere( radius * UnrealSpace.Scale, a, b ) : _scene.Trace.Ray( a, b );
		if ( channels.Contains( 15 ) ) trace = trace.HitTriggers();
		foreach ( var hit in trace.RunAll().Where( h => h.Hit && h.GameObject.IsValid() ).OrderBy( h => h.Distance ) )
		{
			var (actor, comp, channel) = Classify( hit.GameObject, hit.GameObject.Tags.Has( "trigger" ) || hit.GameObject.GetComponent<Collider>() is { IsTrigger: true } );
			if ( !channels.Contains( channel ) || ignore.Contains( actor ) ) continue;
			var result = KismetLib.HitResult( actor, comp, Ue( hit.EndPosition ), new[] { hit.Normal.x, -hit.Normal.y, hit.Normal.z }, start, end );
			result["ImpactPoint"] = Ue( hit.HitPosition );
			result["bStartPenetrating"] = hit.StartedSolid;
			return result;
		}
		return null;
	}

	/// <summary>Host OverlapHook: SphereOverlapActors against the scene's physics shapes, players by their position.</summary>
	static IEnumerable<KObject> SceneOverlap( float[] center, float radius, HashSet<int> channels )
	{
		if ( _scene is null ) yield break;
		var (at, r) = (UnrealSpace.Point( center ), radius * UnrealSpace.Scale);
		if ( channels.Contains( 2 ) )
			foreach ( var pc in _scene.GetAllComponents<PlayerController>() )
				if ( pc.IsValid() && pc.WorldPosition.Distance( at ) <= r + 16 ) yield return PlayerProxy( pc ); // a body's half width
		foreach ( var go in _scene.FindInPhysics( new Sphere( at, r ) ) )
		{
			if ( !go.IsValid() || go.GetComponentInParent<PlayerController>() is not null ) continue;
			var (actor, _, channel) = Classify( go, go.Tags.Has( "trigger" ) || go.GetComponent<Collider>() is { IsTrigger: true } );
			if ( channels.Contains( channel ) ) yield return actor;
		}
	}

	/// <summary>The scene actor a VM-only actor's Fx goes out through (any translated actor; Fx reach every peer).</summary>
	static VotvBlueprintActor Sender( KObject caller ) => ActorOf( caller ) ?? ByInstance.Values.FirstOrDefault( a => a.IsValid() );

	/// <summary>Host, K2_SetActorTransform on a player: only its owner can move it, so the move is sent to every peer and the owner applies it.</summary>
	// shortcut: the actor location of a player is its feet here (the proxies' pose), not VotV's capsule centre; the view keeps its pitch
	static void MovePlayer( PlayerController pc, float[] t, KObject caller )
	{
		var r = KismetLib.Rotator( t[..4] );
		Sender( caller )?.SendFx( 4, pc.GameObject.Id.ToString(), UnrealSpace.Point( t[4..7] ), -r[1], 1 );
	}

	static void RegisterB4( KismetVm vm )
	{
		var n = vm.Natives;
		static string Num( float f ) => f.ToString( "R", CultureInfo.InvariantCulture );
		static string PathOf( object o ) => o is KAsset a ? a.Path : (o as KObject)?.Vars.GetValueOrDefault( "Parent" ) is KAsset p ? p.Path : "";
		vm.TraceHook = SceneTrace;
		vm.OverlapHook = SceneOverlap;

		// SetVisibility keeps bVisible, which ToggleVisibility flips
		var setVisibility = n["SceneComponent.SetVisibility"];
		n["SceneComponent.SetVisibility"] = c => { if ( c.Self != null ) c.Self.Vars["bVisible"] = B( c.Args[0] ); return setVisibility( c ); };

		// ---- dynamic materials: a MID's parameters reach every component using it, as <var>.p_<name> / <var>.c_<name> ----
		static IEnumerable<KComponent> Users( KObject mid ) => (mid?.Vars.GetValueOrDefault( "@users" ) as List<object> ?? new List<object>()).OfType<KComponent>();
		static string Color( object v ) => v is float[] { Length: >= 4 } c ? string.Join( ",", c.Take( 4 ).Select( x => Num( MathF.Round( x, 4 ) ) ) ) : "";
		static void Params( KComponent k, KObject mid )
		{
			foreach ( var (key, value) in mid.Vars )
				if ( key.StartsWith( "@p." ) ) k.Actor.SetEffect( $"{k.Var}.p_{key[3..]}", Num( MathF.Round( F( value ), 4 ) ) );
				else if ( key.StartsWith( "@c." ) ) k.Actor.SetEffect( $"{k.Var}.c_{key[3..]}", Color( value ) );
		}
		var setScalar = n["MaterialInstanceDynamic.SetScalarParameterValue"];
		n["MaterialInstanceDynamic.SetScalarParameterValue"] = c =>
		{
			setScalar( c );
			foreach ( var k in Users( c.Self ) ) k.Actor.SetEffect( $"{k.Var}.p_{c.Args[0]}", Num( MathF.Round( F( c.Args[1] ), 4 ) ) );
			return null;
		};
		var setVector = n["MaterialInstanceDynamic.SetVectorParameterValue"];
		n["MaterialInstanceDynamic.SetVectorParameterValue"] = c =>
		{
			setVector( c );
			foreach ( var k in Users( c.Self ) ) k.Actor.SetEffect( $"{k.Var}.c_{c.Args[0]}", Color( c.Args[1] ) );
			return null;
		};
		var setDecal = n["DecalComponent.SetDecalMaterial"];
		n["DecalComponent.SetDecalMaterial"] = c =>
		{
			setDecal( c );
			if ( c.Self is not KComponent k ) return null;
			k.Actor.SetEffect( k.Var + ".dmat", PathOf( c.Args[0] ) );
			if ( c.Args[0] is KObject { ClassName: "MaterialInstanceDynamic" } mid ) Params( k, mid );
			return null;
		};
		// SetMaterial with a MID: the slot shows its parent and the component follows the MID's parameters
		var setMaterial = n["PrimitiveComponent.SetMaterial"];
		n["PrimitiveComponent.SetMaterial"] = c =>
		{
			if ( c.Args.Length < 2 || c.Args[1] is not KObject { ClassName: "MaterialInstanceDynamic" } mid || c.Self is not KComponent k ) return setMaterial( c );
			if ( mid.Vars.GetValueOrDefault( "@users" ) is List<object> users && !users.Contains( k ) ) users.Add( k );
			k.Actor.SetEffect( $"{k.Var}.mat{I( c.Args[0] )}", PathOf( mid ) );
			Params( k, mid );
			return null;
		};

		// UGameplayStatics::SpawnEmitterAtLocation(WorldContext, EmitterTemplate, Location, Rotation, Scale, bAutoDestroy, PoolingMethod, bAutoActivate): a one-shot on every peer
		// shortcut: rotation and non-uniform scale are dropped (the mean scale is used); the returned component is a stand-in whose calls do nothing
		n["GameplayStatics.SpawnEmitterAtLocation"] = c =>
		{
			if ( c.Args[1] is not KAsset template ) return null;
			var s = c.Arg( 4, new[] { 1f, 1f, 1f } );
			if ( B( c.Arg<object>( 7, true ) ) ) Sender( c.Caller )?.SendFx( 3, template.Path, UnrealSpace.Point( c.Arg( 2, new float[3] ) ), (s[0] + s[1] + s[2]) / 3, 1 );
			return new KObject { Name = template.Name + ".emitter", ClassName = "ParticleSystemComponent" };
		};

		// mainPlayer_C.isExhausted(message, out exhausted): the player's survival by VotV's rule, with its hint when asked
		// shortcut: survival is simulated by each client for its own player, so the host knows only its own; a remote player reads as not exhausted (counted unbound) until survival is synced
		n["mainPlayer_C.isExhausted"] = c =>
		{
			var pc = ControllerOf( c.Self );
			var system = _scene?.GetAllComponents<VotvPlayerSystem>().FirstOrDefault( s => s.IsValid() && s.Player == pc && pc.IsValid() );
			if ( system?.Survival is not { } survival )
			{
				Unbound( c.Vm, "mainPlayer_C.isExhausted (remote player: survival is client-side)" );
				c.Out( 1, false );
				return null;
			}
			var (exhausted, hint) = system.IsVotvMode ? KismetLib.Exhausted( survival.Health, survival.Sleep, survival.Food ) : (false, "");
			if ( exhausted && B( c.Arg<object>( 0, false ) ) ) n["lib_C.addHint"]( new KCall { Vm = c.Vm, Key = "lib_C.addHint", Caller = c.Caller, Args = new object[] { hint, 3f, false, c.Self }, Exprs = Array.Empty<KExpr>() } );
			c.Out( 1, exhausted );
			return null;
		};

		// mainGamemode_C.launchServerMinigame(server, isLol, isDeath, out return): VotV opens its UMG minigame; here the hand-ported
		// VotvServerRack with the server's name opens its terminal with the server's @minigame, and a stand-in widget is returned
		// shortcut: the terminal opens only for the host's own player (the rack's screen is local UI), and solving it repairs through the hand port's receiver, not the translated serverBox's fix(); route the result to fix() when serverBox_C is opted in
		n["mainGamemode_C.launchServerMinigame"] = c =>
		{
			var server = c.Arg<KObject>( 0 );
			var name = server?.Vars.GetValueOrDefault( "name" )?.ToString();
			var pc = _instigator.IsValid() ? _instigator : ControllerOf( PlayerFor( c.Caller ) );
			var rack = _scene?.GetAllComponents<VotvServerRack>().FirstOrDefault( r => r.IsValid() && string.Equals( r.Name, name, StringComparison.OrdinalIgnoreCase ) );
			if ( rack is null || pc is not { IsProxy: false } || !rack.OpenTerminal( pc, I( server?.Vars.GetValueOrDefault( "minigame" ) ) ) )
				Unbound( c.Vm, rack is null ? "mainGamemode_C.launchServerMinigame (no hand-port rack)" : "mainGamemode_C.launchServerMinigame (remote player)" );
			c.Out( 3, new KObject { Name = "serverMinigame", ClassName = "ui_serverMinigame_C", Also = new[] { "UserWidget", "Object" } } );
			return null;
		};
	}
}
