using System;
using System.Globalization;
using Votv.Unreal;
using static Votv.Unreal.KismetVm;

namespace Votv;

// Batch 3 (interaction feedback), host side: the use/look hit, keypad key routing, per-component tooltips, and the engine
// shims whose result every peer sees (text renders, audio components, particles, material parameters, collision type,
// relative scale and world offsets) plus the hand bridges into the hand-port inventory.
static partial class VotvKismet
{
	/// <summary>FKey names a client may send for a focused Blueprint (the keys VotV's keypads read); anything else is dropped.</summary>
	internal static readonly HashSet<string> InputKeys = new( StringComparer.Ordinal )
	{
		"Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine",
		"NumPadZero", "NumPadOne", "NumPadTwo", "NumPadThree", "NumPadFour", "NumPadFive", "NumPadSix", "NumPadSeven", "NumPadEight", "NumPadNine",
		"Add", "Subtract", "Multiply", "Divide", "Decimal", "Enter", "BackSpace",
	};

	/// <summary>The use reach (s&amp;box units) for hits: the same distance HostUse's CallerNear allows.</summary>
	const float Reach = 200;

	/// <summary>
	/// Host: the hit a use or look by <paramref name="pc"/> carries (mainPlayer_C's look trace: component, point, normal).
	/// The client names the point it hit; the host traces from the player's eye to it and keeps it only when that trace
	/// lands on this actor there. Otherwise it traces along the player's own view; a miss is the empty hit.
	/// </summary>
	internal static PropertyBag HitFor( VotvBlueprintActor a, PlayerController pc, Vector3 claimed )
	{
		if ( a?.Instance is not { } inst || !pc.IsValid() ) return KismetLib.HitResult();
		var eye = pc.EyePosition;
		SceneTraceResult Trace( Vector3 to ) => a.Scene.Trace.Ray( eye, to ).IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger", "player" ).Run();
		bool Mine( SceneTraceResult t ) => t.Hit && a.Owns( t.GameObject );
		var tr = default( SceneTraceResult );
		var toward = claimed - eye;
		if ( claimed != Vector3.Zero && toward.Length is > 0.01f and <= Reach )
		{
			tr = Trace( eye + toward.Normal * (toward.Length + 2) );
			if ( !Mine( tr ) || tr.HitPosition.Distance( claimed ) > 3 ) tr = default;
		}
		if ( !Mine( tr ) && !Mine( tr = Trace( eye + pc.EyeAngles.Forward * Reach ) ) ) return KismetLib.HitResult();
		var comp = a.VarOf( tr.GameObject ) is { } v ? inst.Vars.GetValueOrDefault( v ) as KObject : null;
		return KismetLib.HitResult( inst, comp, Ue( tr.HitPosition ), new[] { tr.Normal.x, -tr.Normal.y, tr.Normal.z }, Ue( tr.StartPosition ), Ue( tr.EndPosition ) );
	}

	static readonly Dictionary<BpClass, bool> HitLooks = new();

	/// <summary>Whether a class's lookAt breaks the hit it gets (passwordLock_C picks a key by HitComponent): its tooltip then differs per component.</summary>
	// shortcut: only lookAt's own statements are searched, not functions it calls; widen when a class reads the hit one call deeper
	static bool LooksAtHit( BpClass cls )
	{
		if ( HitLooks.TryGetValue( cls, out var yes ) ) return yes;
		var (owner, fn) = cls.Find( "lookAt" );
		bool Breaks( KExpr x ) => x.Token is EExprToken.FinalFunction or EExprToken.LocalFinalFunction or EExprToken.CallMath && Callee( owner.Pkg, x.Obj ).Key == "GameplayStatics.BreakHitResult" || x.Args.Any( Breaks );
		return HitLooks[cls] = fn != null && fn.Statements.Any( Breaks );
	}

	/// <summary>Whether some player's @anyKeyEvent has this instance bound (a focused keypad): clients then send keys while they look at it.</summary>
	static bool Listening( BpInstance inst ) => Players.Values.Any( p => p.Vars.GetValueOrDefault( "anyKeyEvent" ) is List<KDelegate> l && l.Any( d => d.Target == inst ) );

	/// <summary>
	/// lookAt per hittable component, for a class whose lookAt reads the hit: <c>@tooltip.&lt;var&gt;</c>, which a client
	/// shows when its own look trace lands on that component. Run before the actor-wide tooltip, so lookAt's last call is
	/// the empty hit ("looking at nothing"), as between two looks in VotV.
	/// </summary>
	static void PartTooltips( VotvBlueprintActor a, BpInstance inst, KObject player )
	{
		if ( !LooksAtHit( inst.Class ) ) return;
		for ( var i = 0; i < a.TargetVars.Count; i++ )
		{
			var v = a.TargetVars[i];
			if ( inst.Vars.GetValueOrDefault( v ) is not KComponent k || a.Target( v ) is not { } go || go.GetComponentInChildren<Collider>( true ) is null ) continue;
			var look = Vm.Call( inst, "lookAt", player, KismetLib.HitResult( inst, k, Ue( go.WorldPosition ) ) );
			a.SetEffect( "@tooltip." + v, look is not null && B( look.GetValueOrDefault( "return" ) ) ? look.GetValueOrDefault( "text" ) as string : "" );
		}
	}

	/// <summary>
	/// Host, from a client's RequestInput: kind 1/0 a key pressed/released while it looks at this actor (mainPlayer_C's
	/// anyKeyEvent with @input_alt, only while this actor listens and only VotV's keypad keys), kind 2 its look left the
	/// actor (playerLookAway), kind 3 its look arrived (lookAt, then getActionOptions, which focuses a passwordLock_C).
	/// </summary>
	// shortcut: VotV asks lookAt/getActionOptions every frame while the player looks; here once when the look starts (and on use)
	public static void Input( VotvBlueprintActor a, int kind, string key, bool alt, Vector3 point, PlayerController by )
	{
		if ( !IsHost || Vm is null || !_started || a?.Instance is not { } inst || !by.IsValid() ) return;
		_instigator = by;
		try
		{
			var player = PlayerProxy( by );
			switch ( kind )
			{
				case 0 or 1:
					if ( key is null || !InputKeys.Contains( key ) || player.Vars.GetValueOrDefault( "anyKeyEvent" ) is not List<KDelegate> list || !list.Any( d => d.Target == inst ) ) return;
					player.Vars["input_alt"] = alt;
					var fkey = new PropertyBag { StructName = "Key", ["KeyName"] = key };
					foreach ( var d in list.ToList() ) Vm.Call( d.Target, d.Function, fkey, kind == 1 );
					break;
				case 2:
					if ( inst.Class.Find( "playerLookAway" ).Fn != null ) Vm.Call( inst, "playerLookAway", player );
					break;
				case 3:
					var hit = HitFor( a, by, point );
					player.Vars["hitResult"] = hit;
					if ( inst.Class.Find( "lookAt" ).Fn != null ) Vm.Call( inst, "lookAt", player, hit );
					if ( inst.Class.Find( "getActionOptions" ).Fn != null ) Vm.Call( inst, "getActionOptions", player, hit.GetValueOrDefault( "Component" ), inst, (byte)0 );
					break;
				default: return;
			}
		}
		finally { _instigator = null; }
		RefreshTooltips( kind >= 2 ? inst : null ); // a look changes only this actor; a key can reach its door and pair
	}

	/// <summary>mainPlayer_C."Hold Object" / pickupObjectDirect: a hand-port prop goes into the acting player's hand (host inventory).</summary>
	// shortcut: VotV's pickupObjectDirect grabs the prop physically in front of the player; here it goes into the hand slot like "Hold Object" (the grab is client-owned physics); route a client grab RPC if the difference matters
	static bool Give( KCall c, KObject what, string key )
	{
		var pc = ControllerOf( c.Self ) ?? ControllerOf( PlayerFor( c.Caller ) );
		var meta = PropOf( what );
		if ( meta.IsValid() && pc.IsValid() && VotvWorldSync.Find( _scene ) is { } sync && sync.HostGive( pc, meta.GameObject, 1 ) is not null ) return true;
		Unbound( c.Vm, key + (what is null ? " (no object)" : !meta.IsValid() ? " (not a hand-port prop)" : " (not taken)") );
		return false;
	}

	static void RegisterB3( KismetVm vm )
	{
		var n = vm.Natives;
		static object Effect( KCall c, string what, string value ) { if ( c.Self is KComponent k ) k.Actor.SetEffect( k.Var + "." + what, value ); return null; }
		static string PathOf( object o ) => (o as KAsset)?.Path ?? "";
		static string Num( float f ) => f.ToString( "R", CultureInfo.InvariantCulture );
		static bool Playing( KCall c ) => c.Self is KComponent k && k.Actor.EffectValue( k.Var + ".snd" ) is { Length: > 0 } v && v != "0";

		// UTextRenderComponent::K2_SetText / SetHorizontalAlignment (EHTA_Left, Center, Right): the bound text sign on every peer
		n["TextRenderComponent.K2_SetText"] = c =>
		{
			var text = (c.Args[0]?.ToString() ?? "").Replace( "\r\n", "\n" );
			return Effect( c, "text", (text.Length > 500 ? text[..500] : text).Replace( '\n', VotvBlueprintActor.LineBreak ) );
		};
		n["TextRenderComponent.SetHorizontalAlignment"] = c => Effect( c, "halign", Math.Clamp( I( c.Args[0] ), 0, 2 ).ToString( CultureInfo.InvariantCulture ) );

		// UAudioComponent::SetSound stops the component and plays the new sound when it was playing; the multipliers apply to
		// the playing sound and later plays (rounded, so a timeline fade changes the blob in 0.001 steps, not every frame)
		n["AudioComponent.SetSound"] = c =>
		{
			Effect( c, "sound", PathOf( c.Args[0] ) );
			return Playing( c ) && c.Self is KComponent k ? Effect( c, "snd", k.Actor.NextSerial() ) : null;
		};
		n["AudioComponent.SetVolumeMultiplier"] = c => Effect( c, "vol", Num( MathF.Round( Math.Max( 0, F( c.Args[0] ) ), 3 ) ) );
		n["AudioComponent.SetPitchMultiplier"] = c => Effect( c, "pitch", Num( MathF.Round( F( c.Args[0] ), 3 ) ) );
		// UGameplayStatics::SpawnSoundAttached(Sound, AttachToComponent, AttachPointName, Location, Rotation, LocationType,
		// bStopWhenAttachedToDestroyed, Volume, Pitch, ...): a one-shot at the component (EAttachLocation KeepRelativeOffset:
		// Location is an offset in its space; KeepWorldPosition: a world point; Snap*: the component itself), sent as Fx
		// shortcut: the sound does not follow a moving component and StartTime/attenuation/concurrency are ignored; the returned component is a stand-in whose calls do nothing
		n["GameplayStatics.SpawnSoundAttached"] = c =>
		{
			if ( c.Args[0] is not KAsset sound || c.Args[1] is not KObject attach ) return null; // UE: no sound or no component, no audio component
			var pose = KismetLib.PoseOf( attach );
			var offset = c.Arg( 3, new float[3] );
			var at = I( c.Arg<object>( 5, 0 ) ) switch
			{
				0 => KismetLib.Rotate( pose[..4], new[] { offset[0] * pose[7], offset[1] * pose[8], offset[2] * pose[9] } ).Select( ( x, i ) => x + pose[4 + i] ).ToArray(),
				1 => offset,
				_ => pose[4..7],
			};
			ActorOf( c.Caller )?.SendFx( 1, sound.Path, UnrealSpace.Point( at ), F( c.Arg<object>( 7, 1f ) ), F( c.Arg<object>( 8, 1f ) ) );
			return new KObject { Name = attach.Name + ".spawnedSound", ClassName = "AudioComponent" };
		};

		// UMeshComponent::SetScalarParameterValueOnMaterials: every material's named scalar; every peer sets it as a render attribute
		n["MeshComponent.SetScalarParameterValueOnMaterials"] = c => Effect( c, "p_" + (c.Args[0] as string ?? "None"), Num( MathF.Round( F( c.Args[1] ), 4 ) ) );

		// UParticleSystemComponent::SetTemplate activates the new template when the component auto-activates (the class
		// default) or was active; Deactivate stops it. Every peer runs the Cascade system through VotvParticle.
		// shortcut: recalled UE 4.27 SetTemplate activation (bAutoActivate || was active), not checked against the engine; a deactivated auto-activating component restarts on SetTemplate, which is what passwordLock_C's glow swap needs
		var setTemplate = n["ParticleSystemComponent.SetTemplate"];
		n["ParticleSystemComponent.SetTemplate"] = c =>
		{
			var active = c.Self is KComponent k && k.Actor.EffectValue( k.Var + ".fx" ) is { Length: > 0 };
			setTemplate( c );
			var auto = c.Self?.Vars.GetValueOrDefault( "bAutoActivate" ) is not false;
			return Effect( c, "fx", c.Args[0] is KAsset t && (auto || active) ? t.Path : "" );
		};
		n["ParticleSystemComponent.Deactivate"] = c => Effect( c, "fx", "" );

		n["PrimitiveComponent.WasRecentlyRendered"] = c => vm.Natives["Actor.WasRecentlyRendered"]( c ); // the actor rule, from the component's pose

		// GetComponentBounds: the bound object's model bounds in world space (UE: the component's world AABB), else the VM's
		var bounds = n["KismetSystemLibrary.GetComponentBounds"];
		n["KismetSystemLibrary.GetComponentBounds"] = c =>
		{
			if ( c.Args[0] is not KComponent k || k.Actor.Target( k.Var )?.GetComponentInChildren<ModelRenderer>( true ) is not { Model: { } model } r ) return bounds( c );
			var box = model.Bounds.Transform( r.WorldTransform );
			var e = box.Size / 2 / UnrealSpace.Scale;
			c.Out( 1, Ue( box.Center ) );
			c.Out( 2, new[] { e.x, e.y, e.z } );
			c.Out( 3, e.Length );
			return null;
		};

		// collision: the object type decides whether players are blocked (every peer), responses filter the host's overlap sensing
		var setType = n["PrimitiveComponent.SetCollisionObjectType"];
		n["PrimitiveComponent.SetCollisionObjectType"] = c => { setType( c ); return Effect( c, "obj", I( c.Args[0] ).ToString( CultureInfo.InvariantCulture ) ); };

		// relative scale: the ratio to the scale it had before bytecode first changed it, applied to the built object
		var setScale = n["SceneComponent.SetRelativeScale3D"];
		n["SceneComponent.SetRelativeScale3D"] = c =>
		{
			if ( c.Self is KComponent k ) k.PlacedScale ??= (float[])(k.Vars.GetValueOrDefault( "RelativeScale3D" ) as float[] ?? new[] { 1f, 1f, 1f }).Clone();
			setScale( c );
			if ( c.Self is not KComponent kc ) return null;
			var (v, p) = (c.Arg( 0, new[] { 1f, 1f, 1f } ), kc.PlacedScale);
			string R( int i ) => Num( p[i] == 0 ? v[i] : v[i] / p[i] );
			return Effect( c, "scale", $"{R( 0 )},{R( 1 )},{R( 2 )}" );
		};
		var addOffset = n["SceneComponent.K2_AddWorldOffset"];
		n["SceneComponent.K2_AddWorldOffset"] = c =>
		{
			addOffset( c );
			return c.Self?.Vars.GetValueOrDefault( "RelativeLocation" ) is float[] { Length: 3 } r ? Effect( c, "pos", $"{Num( r[0] )},{Num( r[1] )},{Num( r[2] )}" ) : null;
		};

		// hand bridges: "Hold Object"(useHold, manual, out collected) and pickupObjectDirect(actor, component)
		n["mainPlayer_C.Hold Object"] = c => { c.Out( 2, c.Args.Length > 1 && Give( c, c.Args[1] as KObject, "mainPlayer_C.Hold Object" ) ); return null; };
		n["mainPlayer_C.pickupObjectDirect"] = c => { Give( c, c.Arg<KObject>( 0 ), "mainPlayer_C.pickupObjectDirect" ); return null; };
	}
}
