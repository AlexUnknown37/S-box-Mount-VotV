using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Votv.Unreal.KismetVm;

namespace Votv.Unreal;

/// <summary>
/// Pure shims (math, array, string/text, IsValid, random, latent registration) that need no scene, so probe
/// kismet-test runs them headless. Engine shims live with the host (VotvKismetShims, M3); their keys are listed in
/// <see cref="EngineKeys"/> so bp-census can tell "planned" from "missing".
/// </summary>
public static partial class KismetLib
{
	/// <summary>Engine calls the PoC host must shim (M3). Scene writes go through Effects, never straight to the scene.</summary>
	public static readonly HashSet<string> EngineKeys = new()
	{
		"StaticMeshComponent.SetStaticMesh", "PrimitiveComponent.SetMaterial", "SceneComponent.SetVisibility",
		"SceneComponent.K2_GetComponentLocation", "LightComponent.SetIntensity", "LocalLightComponent.SetAttenuationRadius",
		"GameplayStatics.PlaySound2D", "GameplayStatics.PlaySoundAtLocation", "Actor.IsChildActor",
		// ambientLight_C: rect light size (no s&box target, logged no-ops in the host), actor hide
		"RectLightComponent.SetSourceHeight", "RectLightComponent.SetSourceWidth", "Actor.SetActorHiddenInGame",
		// batch 1 (doors): collision (<var>.col) and audio components (<var>.snd), both synced effects
		"AudioComponent.Play", "AudioComponent.Activate", "AudioComponent.Deactivate", "AudioComponent.SetActive",
		// batch 2: no single viewer in multiplayer, the host approximates it from every player's eye
		"Actor.WasRecentlyRendered",
		// batch 3: text renders, audio and particle components, material parameters, attached one-shots (all synced effects or Fx)
		"TextRenderComponent.K2_SetText", "TextRenderComponent.SetHorizontalAlignment", "AudioComponent.SetSound", "AudioComponent.SetVolumeMultiplier",
		"AudioComponent.SetPitchMultiplier", "GameplayStatics.SpawnSoundAttached", "MeshComponent.SetScalarParameterValueOnMaterials",
		"ParticleSystemComponent.Deactivate", "PrimitiveComponent.WasRecentlyRendered",
		// batch 4: a one-shot Cascade emitter at a point (Fx on every peer)
		"GameplayStatics.SpawnEmitterAtLocation",
	};

	/// <summary>
	/// Engine calls the host skips: no target in s&amp;box yet, or no gameplay effect there. NavModifierComponent.SetAreaClass
	/// changes navmesh area costs; the mount's NPCs read door state (VotvDoor), not the navmesh.
	/// </summary>
	public static readonly HashSet<string> NoopKeys = new()
	{
		"LightComponent.SetIESTexture", "ActorComponent.SetActive", "ActorComponent.K2_DestroyComponent", "Actor.ReceiveBeginPlay",
		"Actor.UserConstructionScript", "Actor.ReceiveTick", "NavModifierComponent.SetAreaClass",
		// batch 3: mobility only gates editor/static lighting and movement warnings; reverb is audio colour with no gameplay
		// state (upgrade: an s&box DSP preset per room); QuitGame from an easter-egg object must not close the host's game
		"SceneComponent.SetMobility", "GameplayStatics.ActivateReverbEffect", "GameplayStatics.DeactivateReverbEffect", "KismetSystemLibrary.QuitGame",
	};

	/// <summary>Hub Blueprint functions and player queries answered by C# bridges (plan section 3.3) instead of being interpreted.</summary>
	public static readonly HashSet<string> BridgeKeys = new()
	{
		"lib_C.getMainGamemode", "lib_C.getMainPlayer", "mainGamemode_C.getObjectFromKey",
		"GameplayStatics.GetPlayerPawn", "GameplayStatics.GetPlayerCharacter", "GameplayStatics.GetPlayerCameraManager", "mainPlayer_C.punch", "lib_C.addHint",
		"GameplayStatics.GetGameInstance", // KismetLib: an unstarted mainGameInstance_C in story mode
		"mainPlayer_C.Hold Object", "mainPlayer_C.pickupObjectDirect", // batch 3: the acting player's hand (hand-port inventory, host)
		// batch 4: KismetLib.B4 (itemBuried broadcasts; calcServerEff and getRandomServerMinigameType run mainGamemode's own bytecode on
		// the bridge object; checkFordDishes broadcasts dishesStop) and the host (isExhausted from survival, launchServerMinigame to VotvServerRack)
		"mainGamemode_C.itemBuried", "mainGamemode_C.checkFordDishes", "mainGamemode_C.calcServerEff", "mainGamemode_C.getRandomServerMinigameType",
		"mainGamemode_C.launchServerMinigame", "mainPlayer_C.isExhausted",
	};

	/// <summary>Hub Blueprints: calls into them need a bridge (census kind "hub" until listed in BridgeKeys).</summary>
	public static readonly HashSet<string> Hubs = new() { "mainGamemode_C", "mainPlayer_C", "daynightCycle_C", "mainPlayerController_C" };

	/// <summary>Engine class parents, for resolving a virtual call on a component or actor to a "Class.Function" shim.</summary>
	public static readonly Dictionary<string, string> NativeParents = new()
	{
		["StaticMeshComponent"] = "MeshComponent", ["SkeletalMeshComponent"] = "SkinnedMeshComponent", ["SkinnedMeshComponent"] = "MeshComponent",
		["MeshComponent"] = "PrimitiveComponent", ["ShapeComponent"] = "PrimitiveComponent", ["BoxComponent"] = "ShapeComponent",
		["SphereComponent"] = "ShapeComponent", ["CapsuleComponent"] = "ShapeComponent", ["BillboardComponent"] = "PrimitiveComponent",
		["ArrowComponent"] = "PrimitiveComponent", ["TextRenderComponent"] = "PrimitiveComponent", ["ParticleSystemComponent"] = "FXSystemComponent",
		["FXSystemComponent"] = "PrimitiveComponent", ["PrimitiveComponent"] = "SceneComponent", ["PointLightComponent"] = "LocalLightComponent",
		["SpotLightComponent"] = "PointLightComponent", ["RectLightComponent"] = "LocalLightComponent", ["LocalLightComponent"] = "LightComponent",
		["LightComponent"] = "LightComponentBase", ["LightComponentBase"] = "SceneComponent", ["AudioComponent"] = "SceneComponent",
		["DecalComponent"] = "SceneComponent", ["SceneComponent"] = "ActorComponent", ["ActorComponent"] = "Object",
		["Character"] = "Pawn", ["Pawn"] = "Actor", ["StaticMeshActor"] = "Actor", ["Actor"] = "Object",
		["TimelineComponent"] = "ActorComponent", ["NavModifierComponent"] = "ActorComponent", ["ChildActorComponent"] = "SceneComponent",
		["PlayerCameraManager"] = "Actor",
		["HierarchicalInstancedStaticMeshComponent"] = "InstancedStaticMeshComponent", ["InstancedStaticMeshComponent"] = "StaticMeshComponent",
	};

	/// <summary>Natives that are constant false in a cooked game: bp-census prunes the branches they guard.</summary>
	public static readonly HashSet<string> ConstFalse = new() { "LowEntryExtendedStandardLibrary.WithEditor", "VictoryBPFunctionLibrary.WorldType__InEditorWorld", "RyRuntimeProjectHelpers.IsWithEditor" };

	/// <summary>
	/// Editor debug toggles bp-census treats as false (triggerBase_C @debugView gates the route particles in fireTrigger).
	/// No placed actor on untitled_1 sets them; the VM still runs the branch if a map does, with its calls unbound.
	/// </summary>
	public static readonly HashSet<string> DebugVars = new() { "debugView", "debugMsg" };

	public static void Register( KismetVm vm )
	{
		var n = vm.Natives;
		void M( string name, KNative f ) => n["KismetMathLibrary." + name] = f;

		// Binary operators over the K2 type pairs: Op_TypeType(a, b)
		foreach ( var t in new[] { "IntInt", "FloatFloat", "ByteByte", "Int64Int64" } )
		{
			var fl = t == "FloatFloat";
			object Num( double v ) => t switch { "IntInt" => (object)(int)v, "ByteByte" => (byte)v, "Int64Int64" => (long)v, _ => (float)v };
			double V( KCall c, int i ) => fl ? F( c.Args[i] ) : c.Args[i] is long l ? l : I( c.Args[i] );
			M( "Add_" + t, c => Num( V( c, 0 ) + V( c, 1 ) ) );
			M( "Subtract_" + t, c => Num( V( c, 0 ) - V( c, 1 ) ) );
			M( "Multiply_" + t, c => Num( V( c, 0 ) * V( c, 1 ) ) );
			M( "Divide_" + t, c => V( c, 1 ) == 0 ? Num( 0 ) : Num( fl ? V( c, 0 ) / V( c, 1 ) : Math.Truncate( V( c, 0 ) / V( c, 1 ) ) ) );
			M( "Less_" + t, c => V( c, 0 ) < V( c, 1 ) );
			M( "Greater_" + t, c => V( c, 0 ) > V( c, 1 ) );
			M( "LessEqual_" + t, c => V( c, 0 ) <= V( c, 1 ) );
			M( "GreaterEqual_" + t, c => V( c, 0 ) >= V( c, 1 ) );
			M( "EqualEqual_" + t, c => V( c, 0 ) == V( c, 1 ) );
			M( "NotEqual_" + t, c => V( c, 0 ) != V( c, 1 ) );
		}
		foreach ( var t in new[] { "NameName", "ObjectObject", "BoolBool", "ClassClass", "VectorVector" } )
		{
			M( "EqualEqual_" + t, c => Same( c.Args[0], c.Args[1] ) );
			M( "NotEqual_" + t, c => !Same( c.Args[0], c.Args[1] ) );
		}
		M( "Percent_IntInt", c => I( c.Args[1] ) == 0 ? 0 : I( c.Args[0] ) % I( c.Args[1] ) );
		M( "Percent_FloatFloat", c => F( c.Args[1] ) == 0 ? 0f : F( c.Args[0] ) % F( c.Args[1] ) );
		M( "MultiplyMultiply_FloatFloat", c => (float)Math.Pow( F( c.Args[0] ), F( c.Args[1] ) ) );
		M( "Not_PreBool", c => !B( c.Args[0] ) );
		M( "BooleanAND", c => B( c.Args[0] ) && B( c.Args[1] ) );
		M( "BooleanOR", c => B( c.Args[0] ) || B( c.Args[1] ) );
		M( "BooleanXOR", c => B( c.Args[0] ) ^ B( c.Args[1] ) );
		M( "BooleanNAND", c => !(B( c.Args[0] ) && B( c.Args[1] )) );
		M( "FMax", c => Math.Max( F( c.Args[0] ), F( c.Args[1] ) ) );
		M( "FMin", c => Math.Min( F( c.Args[0] ), F( c.Args[1] ) ) );
		M( "Max", c => Math.Max( I( c.Args[0] ), I( c.Args[1] ) ) );
		M( "Min", c => Math.Min( I( c.Args[0] ), I( c.Args[1] ) ) );
		M( "FClamp", c => Math.Clamp( F( c.Args[0] ), F( c.Args[1] ), Math.Max( F( c.Args[1] ), F( c.Args[2] ) ) ) );
		M( "Clamp", c => Math.Clamp( I( c.Args[0] ), I( c.Args[1] ), Math.Max( I( c.Args[1] ), I( c.Args[2] ) ) ) );
		M( "Abs", c => Math.Abs( F( c.Args[0] ) ) );
		M( "Abs_Int", c => Math.Abs( I( c.Args[0] ) ) );
		M( "Lerp", c => F( c.Args[0] ) + (F( c.Args[1] ) - F( c.Args[0] )) * F( c.Args[2] ) );
		M( "FTrunc", c => (int)F( c.Args[0] ) );
		M( "Round", c => (int)Math.Round( F( c.Args[0] ), MidpointRounding.AwayFromZero ) );
		M( "FFloor", c => (int)Math.Floor( F( c.Args[0] ) ) );
		M( "FCeil", c => (int)Math.Ceiling( F( c.Args[0] ) ) );
		M( "Conv_IntToFloat", c => (float)I( c.Args[0] ) );
		M( "Conv_ByteToInt", c => I( c.Args[0] ) );
		M( "Conv_IntToByte", c => (byte)I( c.Args[0] ) );
		M( "Conv_BoolToInt", c => B( c.Args[0] ) ? 1 : 0 );
		M( "Conv_BoolToFloat", c => B( c.Args[0] ) ? 1f : 0f );
		M( "Conv_IntToBool", c => I( c.Args[0] ) != 0 );
		M( "MakeVector", c => new[] { F( c.Args[0] ), F( c.Args[1] ), F( c.Args[2] ) } );
		M( "MakeVector2D", c => new[] { F( c.Args[0] ), F( c.Args[1] ) } );
		M( "MakeRotator", c => new[] { F( c.Args[1] ), F( c.Args[2] ), F( c.Args[0] ) } ); // (Roll, Pitch, Yaw) -> stored Pitch, Yaw, Roll
		M( "BreakVector", c => { var v = c.Arg( 0, new float[3] ); c.Out( 1, v[0] ); c.Out( 2, v[1] ); c.Out( 3, v[2] ); return null; } );
		M( "BreakVector2D", c => { var v = c.Arg( 0, new float[2] ); c.Out( 1, v[0] ); c.Out( 2, v[1] ); return null; } );
		M( "Conv_Vector2DToVector", c => { var v = c.Arg( 0, new float[2] ); return new[] { v[0], v[1], F( c.Args[1] ) }; } );
		M( "RandomFloat", c => (float)c.Vm.Rng.NextDouble() );
		M( "RandomFloatInRange", c => F( c.Args[0] ) + (F( c.Args[1] ) - F( c.Args[0] )) * (float)c.Vm.Rng.NextDouble() );
		M( "RandomInteger", c => I( c.Args[0] ) <= 0 ? 0 : c.Vm.Rng.Next( I( c.Args[0] ) ) );
		M( "RandomIntegerInRange", c => I( c.Args[1] ) < I( c.Args[0] ) ? I( c.Args[0] ) : c.Vm.Rng.Next( I( c.Args[0] ), I( c.Args[1] ) + 1 ) );
		M( "RandomBool", c => c.Vm.Rng.Next( 2 ) == 1 );
		M( "RandomBoolWithWeight", c => F( c.Args[0] ) > 0 && c.Vm.Rng.NextDouble() <= F( c.Args[0] ) );

		// KismetArrayLibrary: arrays arrive by reference (the stored List), so in-place edits are the UE semantics.
		void A( string name, KNative f ) => n["KismetArrayLibrary." + name] = f;
		static List<object> L( KCall c ) => c.Args[0] as List<object> ?? new List<object>();
		A( "Array_Length", c => L( c ).Count );
		A( "Array_LastIndex", c => L( c ).Count - 1 );
		A( "Array_IsValidIndex", c => I( c.Args[1] ) >= 0 && I( c.Args[1] ) < L( c ).Count );
		A( "Array_Get", c =>
		{
			var l = L( c );
			var i = I( c.Args[1] );
			if ( i >= 0 && i < l.Count ) c.Out( 2, l[i] );
			else c.Vm.Log( $"[kismet] {c.Caller}: Array_Get index {i} out of bounds ({l.Count}) @{c.Offset}" );
			return null;
		} );
		A( "Array_Set", c =>
		{
			var l = L( c );
			var i = I( c.Args[1] );
			if ( i >= l.Count && B( c.Args[3] ) ) while ( l.Count <= i ) l.Add( null ); // shortcut: grown slots are null, not the element default
			if ( i >= 0 && i < l.Count ) l[i] = Copy( c.Args[2] );
			return null;
		} );
		A( "Array_Add", c => { L( c ).Add( Copy( c.Args[1] ) ); return L( c ).Count - 1; } );
		A( "Array_AddUnique", c => { var l = L( c ); var i = l.FindIndex( x => Same( x, c.Args[1] ) ); if ( i >= 0 ) return -1; l.Add( Copy( c.Args[1] ) ); return l.Count - 1; } );
		A( "Array_Append", c => { L( c ).AddRange( (c.Args[1] as List<object> ?? new()).Select( Copy ) ); return null; } );
		A( "Array_Insert", c => { var l = L( c ); var i = I( c.Args[2] ); if ( i >= 0 && i <= l.Count ) l.Insert( i, Copy( c.Args[1] ) ); return null; } );
		A( "Array_Clear", c => { L( c ).Clear(); return null; } );
		A( "Array_Resize", c => { var l = L( c ); var size = Math.Max( 0, I( c.Args[1] ) ); while ( l.Count > size ) l.RemoveAt( l.Count - 1 ); while ( l.Count < size ) l.Add( null ); return null; } );
		A( "Array_Find", c => L( c ).FindIndex( x => Same( x, c.Args[1] ) ) );
		A( "Array_Contains", c => L( c ).Any( x => Same( x, c.Args[1] ) ) );
		A( "Array_Remove", c => { var l = L( c ); var i = I( c.Args[1] ); if ( i >= 0 && i < l.Count ) l.RemoveAt( i ); return null; } );
		A( "Array_RemoveItem", c => L( c ).RemoveAll( x => Same( x, c.Args[1] ) ) > 0 );
		A( "Array_Shuffle", c => { var l = L( c ); for ( var i = l.Count - 1; i > 0; i-- ) { var j = c.Vm.Rng.Next( i + 1 ); (l[i], l[j]) = (l[j], l[i]); } return null; } );

		// KismetSystemLibrary / KismetTextLibrary / KismetStringLibrary
		void S( string name, KNative f ) => n["KismetSystemLibrary." + name] = f;
		S( "IsValid", c => c.Args[0] is KObject and not BpInstance { Destroyed: true } ); // a destroyed actor is pending kill
		S( "IsValidClass", c => c.Args[0] != null );
		foreach ( var lit in new[] { "MakeLiteralText", "MakeLiteralString", "MakeLiteralName", "MakeLiteralInt", "MakeLiteralFloat", "MakeLiteralBool", "MakeLiteralByte" } )
			S( lit, c => c.Args[0] );
		S( "PrintString", c => { c.Vm.Log( $"[kismet] PrintString: {c.Args[1]}" ); return null; } );
		S( "PrintText", c => { c.Vm.Log( $"[kismet] PrintText: {c.Args[1]}" ); return null; } );
		S( "Delay", c => { c.Vm.Delay( c.Args[2] as PropertyBag ?? new PropertyBag(), F( c.Args[1] ), false ); return null; } );
		S( "RetriggerableDelay", c => { c.Vm.Delay( c.Args[2] as PropertyBag ?? new PropertyBag(), F( c.Args[1] ), true ); return null; } );
		S( "K2_SetTimerDelegate", c => Handle( c.Vm.SetTimer( c.Args[0] as KDelegate, F( c.Args[1] ), B( c.Args[2] ), F( c.Arg<object>( 3 ) ) ) ) );
		S( "K2_ClearAndInvalidateTimerHandle", c => { c.Vm.ClearTimer( (c.Args[1] as PropertyBag)?.Get( "Handle", 0 ) ?? 0 ); c.Out( 1, Handle( 0 ) ); return null; } );
		S( "K2_ClearTimerHandle", c => { c.Vm.ClearTimer( (c.Args[1] as PropertyBag)?.Get( "Handle", 0 ) ?? 0 ); return null; } );
		static PropertyBag Handle( int h ) => new() { StructName = "TimerHandle", ["Handle"] = h };

		void T( string name, KNative f ) => n["KismetTextLibrary." + name] = f;
		foreach ( var conv in new[] { "Conv_TextToString", "Conv_NameToText", "Conv_StringToText" } ) T( conv, c => c.Args[0]?.ToString() ?? "" );
		// UKismetTextLibrary::Conv_IntToText(Value, bAlwaysSign, bUseGrouping = true, MinimumIntegralDigits = 1, MaximumIntegralDigits = 324): grouped like FText::AsNumber
		T( "Conv_IntToText", c => FormatNumber( I( c.Args[0] ), 0, B( c.Arg<object>( 1, false ) ), B( c.Arg<object>( 2, true ) ), I( c.Arg<object>( 3, 1 ) ), I( c.Arg<object>( 4, 324 ) ), 0, 0 ) );
		T( "TextIsEmpty", c => string.IsNullOrEmpty( c.Args[0] as string ) );
		void Str( string name, KNative f ) => n["KismetStringLibrary." + name] = f;
		foreach ( var conv in new[] { "Conv_NameToString", "Conv_StringToName" } ) Str( conv, c => c.Args[0]?.ToString() ?? "None" );
		Str( "Conv_IntToString", c => I( c.Args[0] ).ToString( CultureInfo.InvariantCulture ) );
		Str( "Conv_FloatToString", c => F( c.Args[0] ).ToString( "0.000000", CultureInfo.InvariantCulture ) );
		Str( "Conv_BoolToString", c => B( c.Args[0] ) ? "true" : "false" );
		Str( "Concat_StrStr", c => $"{c.Args[0]}{c.Args[1]}" );
		Str( "Len", c => (c.Args[0] as string ?? "").Length );
		Str( "EqualEqual_StrStr", c => Same( c.Args[0], c.Args[1] ) );
		Str( "NotEqual_StrStr", c => !Same( c.Args[0], c.Args[1] ) );

		// Editor-only checks are false in a cooked game.
		foreach ( var key in ConstFalse ) n[key] = _ => false;
		// LowEntry, used by lib_C.generateRandomKey (getKey on an actor without a saved key)
		n["LowEntryExtendedStandardLibrary.GenerateRandomBytes"] = c =>
		{
			c.Out( 1, Enumerable.Range( 0, Math.Max( 0, I( c.Args[0] ) ) ).Select( _ => (object)(byte)c.Vm.Rng.Next( 256 ) ).ToList() );
			return null;
		};
		n["LowEntryExtendedStandardLibrary.BytesToBase64Url"] = c =>
			Base64Url( (c.Args[0] as List<object> ?? new()).Skip( Math.Max( 0, I( c.Args[1] ) ) ).Take( Math.Max( 0, I( c.Args[2] ) ) ).Select( b => (byte)I( b ) ).ToArray() );

		RegisterB1( vm );
		RegisterB2( vm );
		RegisterB3( vm );
		RegisterB4( vm );
	}

	// ---- batch 1 (doors): vector math, actor transforms, classes, timelines, deferred spawn ----

	static float[] Vec( KCall c, int i ) => c.Args[i] is float[] { Length: >= 3 } v ? v : new float[3];
	static float[] Add3( float[] a, float[] b ) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
	static float[] Sub3( float[] a, float[] b ) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
	static float[] Mul3( float[] a, float s ) => new[] { a[0] * s, a[1] * s, a[2] * s };
	static float Dot3( float[] a, float[] b ) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

	/// <summary>The identity FTransform as the VM stores it: rotation quat (x, y, z, w), translation, scale.</summary>
	public static float[] IdentityTransform() => new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 1, 1 };

	/// <summary>An actor's world FTransform (identity without a pose).</summary>
	public static float[] PoseOf( KObject o ) => o?.Pose?.Invoke() is { Length: 10 } p ? p : IdentityTransform();

	/// <summary>FRotator (pitch, yaw, roll degrees) to a unit quaternion (x, y, z, w), as FRotator::Quaternion builds it.</summary>
	public static float[] Quat( float[] r )
	{
		const double half = Math.PI / 360;
		double sp = Math.Sin( r[0] * half ), cp = Math.Cos( r[0] * half ), sy = Math.Sin( r[1] * half ), cy = Math.Cos( r[1] * half ),
			sr = Math.Sin( r[2] * half ), cr = Math.Cos( r[2] * half );
		return new[] { (float)(cr * sp * sy - sr * cp * cy), (float)(-cr * sp * cy - sr * cp * sy), (float)(cr * cp * sy - sr * sp * cy), (float)(cr * cp * cy + sr * sp * sy) };
	}

	/// <summary>Unit quaternion to FRotator (pitch, yaw, roll), with FQuat::Rotator's gimbal-lock handling at pitch ±90.</summary>
	public static float[] Rotator( float[] q )
	{
		double x = q[0], y = q[1], z = q[2], w = q[3], deg = 180 / Math.PI;
		var test = z * x - w * y;
		var yaw = Math.Atan2( 2 * (w * z + x * y), 1 - 2 * (y * y + z * z) ) * deg;
		static double Axis( double a ) { a %= 360; if ( a < 0 ) a += 360; return a > 180 ? a - 360 : a; }
		if ( test < -0.4999995 ) return new[] { -90f, (float)yaw, (float)Axis( -yaw - 2 * Math.Atan2( x, w ) * deg ) };
		if ( test > 0.4999995 ) return new[] { 90f, (float)yaw, (float)Axis( yaw - 2 * Math.Atan2( x, w ) * deg ) };
		return new[] { (float)(Math.Asin( 2 * test ) * deg), (float)yaw, (float)(Math.Atan2( -2 * (w * x + y * z), 1 - 2 * (x * x + y * y) ) * deg) };
	}

	/// <summary>Rotates a vector by a unit quaternion: v + 2w(q × v) + 2 q × (q × v).</summary>
	public static float[] Rotate( float[] q, float[] v )
	{
		float cx = q[1] * v[2] - q[2] * v[1], cy = q[2] * v[0] - q[0] * v[2], cz = q[0] * v[1] - q[1] * v[0];
		float ccx = q[1] * cz - q[2] * cy, ccy = q[2] * cx - q[0] * cz, ccz = q[0] * cy - q[1] * cx;
		return new[] { v[0] + 2 * (q[3] * cx + ccx), v[1] + 2 * (q[3] * cy + ccy), v[2] + 2 * (q[3] * cz + ccz) };
	}

	/// <summary>A world matrix (rows: scaled X, Y, Z axes, then translation) as an FTransform, the rotation from the normalised axes.</summary>
	// shortcut: a mirrored (negative determinant) matrix keeps its scale positive, so its rotation is off; no translated actor is mirrored on untitled_1
	public static float[] TransformOf( UMatrix m )
	{
		float sx = MathF.Sqrt( m.M00 * m.M00 + m.M01 * m.M01 + m.M02 * m.M02 ), sy = MathF.Sqrt( m.M10 * m.M10 + m.M11 * m.M11 + m.M12 * m.M12 ),
			sz = MathF.Sqrt( m.M20 * m.M20 + m.M21 * m.M21 + m.M22 * m.M22 );
		var r = new float[3, 3]
		{
			{ m.M00 / Math.Max( sx, 1e-8f ), m.M01 / Math.Max( sx, 1e-8f ), m.M02 / Math.Max( sx, 1e-8f ) },
			{ m.M10 / Math.Max( sy, 1e-8f ), m.M11 / Math.Max( sy, 1e-8f ), m.M12 / Math.Max( sy, 1e-8f ) },
			{ m.M20 / Math.Max( sz, 1e-8f ), m.M21 / Math.Max( sz, 1e-8f ), m.M22 / Math.Max( sz, 1e-8f ) },
		};
		var q = new float[4];
		var trace = r[0, 0] + r[1, 1] + r[2, 2];
		if ( trace > 0 )
		{
			var s = 0.5f / MathF.Sqrt( trace + 1 );
			(q[0], q[1], q[2], q[3]) = ((r[1, 2] - r[2, 1]) * s, (r[2, 0] - r[0, 2]) * s, (r[0, 1] - r[1, 0]) * s, 0.25f / s);
		}
		else
		{
			var i = r[1, 1] > r[0, 0] ? 1 : 0;
			if ( r[2, 2] > r[i, i] ) i = 2;
			int j = (i + 1) % 3, k = (j + 1) % 3;
			var root = MathF.Sqrt( r[i, i] - r[j, j] - r[k, k] + 1 );
			var s = 0.5f / root;
			q[i] = 0.5f * root;
			q[3] = (r[j, k] - r[k, j]) * s;
			q[j] = (r[i, j] + r[j, i]) * s;
			q[k] = (r[i, k] + r[k, i]) * s;
		}
		return new[] { q[0], q[1], q[2], q[3], m.TX, m.TY, m.TZ, sx, sy, sz };
	}

	/// <summary>UKismetMathLibrary::EaseAlpha over EEasingFunc (Linear, Step, Sinusoidal/Ease/Expo/Circular In, Out, InOut).</summary>
	public static float EaseAlpha( float a, int func, float exp, int steps )
	{
		static float In( float a, float e ) => MathF.Pow( a, e );
		static float Out( float a, float e ) => 1 - MathF.Pow( 1 - a, e );
		static float InOut( float a, Func<float, float> i, Func<float, float> o ) => a < 0.5f ? i( a * 2 ) * 0.5f : o( a * 2 - 1 ) * 0.5f + 0.5f;
		static float SinIn( float a ) => 1 - MathF.Cos( a * MathF.PI / 2 );
		static float SinOut( float a ) => MathF.Sin( a * MathF.PI / 2 );
		static float ExpIn( float a ) => a == 0 ? 0 : MathF.Pow( 2, 10 * (a - 1) );
		static float ExpOut( float a ) => a == 1 ? 1 : 1 - MathF.Pow( 2, -10 * a );
		static float CircIn( float a ) => 1 - MathF.Sqrt( 1 - a * a );
		static float CircOut( float a ) => MathF.Sqrt( 1 - (a - 1) * (a - 1) );
		return func switch
		{
			1 => steps <= 1 || a <= 0 ? 0 : a >= 1 ? 1 : MathF.Floor( a * steps ) / (steps - 1),
			2 => SinIn( a ), 3 => SinOut( a ), 4 => InOut( a, SinIn, SinOut ),
			5 => In( a, exp ), 6 => Out( a, exp ), 7 => InOut( a, x => In( x, exp ), x => Out( x, exp ) ),
			8 => ExpIn( a ), 9 => ExpOut( a ), 10 => InOut( a, ExpIn, ExpOut ),
			11 => CircIn( a ), 12 => CircOut( a ), 13 => InOut( a, CircIn, CircOut ),
			_ => a,
		};
	}

	static void RegisterB1( KismetVm vm )
	{
		var n = vm.Natives;
		void M( string name, KNative f ) => n["KismetMathLibrary." + name] = f;
		M( "Add_VectorVector", c => Add3( Vec( c, 0 ), Vec( c, 1 ) ) );
		M( "Subtract_VectorVector", c => Sub3( Vec( c, 0 ), Vec( c, 1 ) ) );
		M( "Multiply_VectorFloat", c => Mul3( Vec( c, 0 ), F( c.Args[1] ) ) );
		M( "Dot_VectorVector", c => Dot3( Vec( c, 0 ), Vec( c, 1 ) ) );
		// FVector::GetSafeNormal(Tolerance): unchanged at length 1, zero below the squared tolerance
		M( "Normal", c =>
		{
			var v = Vec( c, 0 );
			var sq = Dot3( v, v );
			return sq == 1 ? (float[])v.Clone() : sq < F( c.Args[1] ) ? new float[3] : Mul3( v, 1 / MathF.Sqrt( sq ) );
		} );
		M( "VSize", c => MathF.Sqrt( Dot3( Vec( c, 0 ), Vec( c, 0 ) ) ) );
		M( "Vector_Distance", c => { var d = Sub3( Vec( c, 0 ), Vec( c, 1 ) ); return MathF.Sqrt( Dot3( d, d ) ); } );
		M( "VLerp", c => Add3( Vec( c, 0 ), Mul3( Sub3( Vec( c, 1 ), Vec( c, 0 ) ), F( c.Args[2] ) ) ) );
		// FMath::VInterpTo: target when speed <= 0 or already within KINDA_SMALL_NUMBER (squared), else a clamped step
		M( "VInterpTo", c =>
		{
			var (cur, target, dt, speed) = (Vec( c, 0 ), Vec( c, 1 ), F( c.Args[2] ), F( c.Args[3] ));
			var d = Sub3( target, cur );
			return speed <= 0 || Dot3( d, d ) < 1e-4f ? (float[])target.Clone() : Add3( cur, Mul3( d, Math.Clamp( dt * speed, 0, 1 ) ) );
		} );
		M( "Ease", c => { var (a, b) = (F( c.Args[0] ), F( c.Args[1] )); return a + (b - a) * EaseAlpha( F( c.Args[2] ), I( c.Args[3] ), F( c.Arg<object>( 4, 2f ) ), I( c.Arg<object>( 5, 2 ) ) ); } );
		M( "SelectFloat", c => B( c.Args[2] ) ? F( c.Args[0] ) : F( c.Args[1] ) );
		M( "BreakRotator", c => { var r = Vec( c, 0 ); c.Out( 1, r[2] ); c.Out( 2, r[0] ); c.Out( 3, r[1] ); return null; } ); // (InRot, out Roll, out Pitch, out Yaw)
		M( "MakeTransform", c =>
		{
			var (loc, q, s) = (Vec( c, 0 ), Quat( Vec( c, 1 ) ), Vec( c, 2 ));
			return new[] { q[0], q[1], q[2], q[3], loc[0], loc[1], loc[2], s[0], s[1], s[2] };
		} );

		// Actor transform reads, from the object's pose (host: the placed actor's world transform; players: live)
		n["Actor.GetTransform"] = c => (float[])PoseOf( c.Self ).Clone();
		n["Actor.K2_GetActorLocation"] = c => PoseOf( c.Self )[4..7];
		n["Actor.K2_GetActorRotation"] = c => Rotator( PoseOf( c.Self )[..4] );
		n["Actor.GetActorRightVector"] = c => Rotate( PoseOf( c.Self )[..4], new[] { 0f, 1f, 0f } );

		n["GameplayStatics.GetObjectClass"] = c => c.Args[0] is KObject o ? new KClassOf( o ) : null;
		// UKismetSystemLibrary::SetNamePropertyByName sets only a name property the object's class declares
		n["KismetSystemLibrary.SetNamePropertyByName"] = c =>
		{
			if ( c.Args[0] is KObject o && c.Args[1] is string prop && (o is not BpInstance || o.Vars.ContainsKey( prop )) ) o.Vars[prop] = c.Args[2] as string ?? "None";
			return null;
		};

		void Tl( string name, Action<KismetVm, KTimeline, KCall> f ) => n["TimelineComponent." + name] = c => { if ( c.Self is KTimeline t ) f( c.Vm, t, c ); return null; };
		Tl( "Play", ( vm, t, _ ) => vm.TimelinePlay( t, false ) );
		Tl( "PlayFromStart", ( vm, t, _ ) => vm.TimelinePlay( t, false, fromStart: true ) );
		Tl( "Reverse", ( vm, t, _ ) => vm.TimelinePlay( t, true ) );
		Tl( "SetNewTime", ( vm, t, c ) => vm.TimelineSetTime( t, F( c.Args[0] ) ) );

		// The VM side of a relative move: the component's @RelativeLocation (the host also writes the <var>.pos effect)
		n["SceneComponent.K2_SetRelativeLocation"] = c =>
		{
			if ( c.Self != null ) c.Self.Vars["RelativeLocation"] = (float[])Vec( c, 0 ).Clone();
			c.Out( 2, new PropertyBag { StructName = "HitResult" } ); // shortcut: sweep is ignored (no door call sweeps); the hit result stays empty
			return null;
		};

		// Deferred spawn: Begin makes the instance (not started) at the transform; Finish hands it to the host (VotvKismet).
		var spawns = 0;
		n["GameplayStatics.BeginDeferredActorSpawnFromClass"] = c =>
		{
			var transform = c.Args[2] is float[] { Length: 10 } t ? (float[])t.Clone() : IdentityTransform();
			KObject o;
			if ( c.Args[1] is KAsset { ClassName: { } kind } a && kind.EndsWith( "BlueprintGeneratedClass" ) )
			{
				var inst = c.Vm.Spawn( c.Vm.Load( a.Path ), $"{a.Name}_spawn{++spawns}" );
				c.Vm.AttachComponents( inst, ( v, type ) => new KObject { Name = $"{inst.Name}.{v}", ClassName = type } );
				o = inst;
			}
			else if ( c.Args[1] is KAsset native ) o = new KObject { Name = $"{native.Name}_spawn{++spawns}", ClassName = native.Name };
			else return null; // UE: no class, no actor
			o.Pose = () => transform;
			return o;
		};
		n["GameplayStatics.FinishSpawningActor"] = c =>
		{
			if ( c.Args[0] is not KObject o ) return null;
			if ( c.Args[1] is float[] { Length: 10 } t ) { var at = (float[])t.Clone(); o.Pose = () => at; }
			return c.Vm.FinishSpawn( o, c.Caller );
		};
	}

	// ---- batch 2 (ticking actors, actor movement, runtime tickers) ----

	/// <summary>Hamilton product a * b (FQuat: rotate by b, then by a).</summary>
	public static float[] QMul( float[] a, float[] b ) => new[]
	{
		a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1],
		a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0],
		a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3],
		a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2],
	};

	/// <summary>FVector::RotateAngleAxis (the axis made safe-normal first, as UKismetMathLibrary::RotateAngleAxis does).</summary>
	public static float[] RotateAngleAxis( float[] v, float degrees, float[] axis )
	{
		var len = MathF.Sqrt( Dot3( axis, axis ) );
		var (x, y, z) = len < 1e-8f ? (0f, 0f, 0f) : (axis[0] / len, axis[1] / len, axis[2] / len);
		var (s, c) = (MathF.Sin( degrees * MathF.PI / 180 ), MathF.Cos( degrees * MathF.PI / 180 ));
		float xx = x * x, yy = y * y, zz = z * z, xy = x * y, yz = y * z, zx = z * x, xs = x * s, ys = y * s, zs = z * s, omc = 1 - c;
		return new[]
		{
			(omc * xx + c) * v[0] + (omc * xy - zs) * v[1] + (omc * zx + ys) * v[2],
			(omc * xy + zs) * v[0] + (omc * yy + c) * v[1] + (omc * yz - xs) * v[2],
			(omc * zx - ys) * v[0] + (omc * yz + xs) * v[1] + (omc * zz + c) * v[2],
		};
	}

	/// <summary>The SCS root component variable of a Blueprint class: the root node of the base-most class that adds one.</summary>
	public static string RootVar( BpClass cls ) => cls.Chain().Reverse().Select( k => k.RootVar ).FirstOrDefault( v => v != null );

	/// <summary>
	/// The runtime tickers mainGamemode spawns in its BeginPlay (literal ticker_* classes of its
	/// BeginDeferredActorSpawnFromClass calls), in bytecode order, read from the pak so a VotV update's new tickers show up.
	/// </summary>
	public static List<(string Name, string Path)> GamemodeTickers( KismetVm vm )
	{
		var gm = vm.Load( "VotV/Content/main/mainGamemode" );
		var found = new List<(string, string)>();
		void Walk( KExpr x )
		{
			if ( x.Token is EExprToken.FinalFunction or EExprToken.LocalFinalFunction or EExprToken.CallMath && Callee( gm.Pkg, x.Obj ).Key == "GameplayStatics.BeginDeferredActorSpawnFromClass"
				&& x.Args.Length > 1 && x.Args[1].Token == EExprToken.ObjectConst && gm.Pkg.ObjectName( x.Args[1].Obj ) is { } name && name.StartsWith( "ticker_" )
				&& gm.Pkg.ImportPackagePath( x.Args[1].Obj ) is { } path && !found.Any( f => f.Item1 == name ) )
				found.Add( (name, path) );
			foreach ( var a in x.Args ) Walk( a );
		}
		foreach ( var st in gm.Ubergraph?.Statements ?? Array.Empty<KExpr>() ) Walk( st );
		return found;
	}

	/// <summary>K2_*PropertyByName: sets a property the object's class declares (UE finds it by name on the class; others are ignored).</summary>
	static object SetByName( KCall c, object value )
	{
		if ( c.Args[0] is KObject o && c.Args[1] is string prop && (o is not BpInstance || o.Vars.ContainsKey( prop )) ) o.Vars[prop] = value;
		return null;
	}

	static void RegisterB2( KismetVm vm )
	{
		var n = vm.Natives;
		void M( string name, KNative f ) => n["KismetMathLibrary." + name] = f;

		// UKismetArrayLibrary::Array_Random: a random element and its index; an empty array gives the default item and -1
		n["KismetArrayLibrary.Array_Random"] = c =>
		{
			var l = c.Args[0] as List<object> ?? new List<object>();
			var i = l.Count > 0 ? c.Vm.Rng.Next( l.Count ) : -1;
			c.Out( 1, i >= 0 ? l[i] : null ); // shortcut: an empty array's item is None, not the element type's default; fine for object arrays (every B2 caller)
			c.Out( 2, i );
			return null;
		};
		// FMath::RandPointInBox(FBox(Origin - Extent, Origin + Extent)): each axis uniform in its range
		M( "RandomPointInBoundingBox", c =>
		{
			var (o, e) = (Vec( c, 0 ), Vec( c, 1 ));
			return Enumerable.Range( 0, 3 ).Select( i => o[i] - e[i] + 2 * e[i] * (float)c.Vm.Rng.NextDouble() ).ToArray();
		} );
		M( "RotateAngleAxis", c => RotateAngleAxis( Vec( c, 0 ), F( c.Args[1] ), Vec( c, 2 ) ) );
		// UKismetNodeHelperLibrary::GetValidValue (byte to enum): the value when the enum has it, else the enum's max value (its _MAX)
		n["KismetNodeHelperLibrary.GetValidValue"] = c =>
		{
			var v = (byte)I( c.Args[1] );
			if ( c.Args[0] is not KAsset e ) return (byte)255; // no enum: INDEX_NONE as uint8
			// shortcut: an unreadable enum passes the value through
			return c.Vm.EnumValues( e.Path ) is { Length: > 0 } names ? names.Any( x => x.Value == v ) ? v : (byte)names.Max( x => x.Value ) : v;
		};
		n["KismetSystemLibrary.SetBoolPropertyByName"] = c => SetByName( c, B( c.Args[2] ) );
		n["KismetSystemLibrary.SetStringPropertyByName"] = c => SetByName( c, c.Args[2] as string ?? "" );
		// VictoryBPFunctionLibrary "+=" / "-=": edits the referenced float in place and also returns it through FloatOut
		foreach ( var (name, sign) in new[] { ("VictoryFloatPlusEquals", 1f), ("VictoryFloatMinusEquals", -1f) } )
			n["VictoryBPFunctionLibrary." + name] = c =>
			{
				var v = F( c.Args[0] ) + sign * F( c.Args[1] );
				c.Out( 0, v );
				c.Out( 2, v );
				return null;
			};

		// ticks (KismetVm.BeginPlay registers them; the VM clock dispatches ReceiveTick)
		n["GameplayStatics.GetWorldDeltaSeconds"] = c => c.Vm.Delta;
		n["Actor.SetActorTickInterval"] = c => { c.Vm.SetTickInterval( c.Self as BpInstance, F( c.Args[0] ) ); return null; };
		n["Actor.SetActorTickEnabled"] = c => { c.Vm.SetTickEnabled( c.Self as BpInstance, B( c.Args[0] ) ); return null; };
		n["Actor.IsActorTickEnabled"] = c => c.Self is BpInstance { TickEnabled: true };

		// actors in play: UE leaves the iteration order unspecified; this is begin order (placed actors, then spawns)
		// shortcut: only VM actors are found, not hand-port ones (a translated class asking for serverBox_C gets none); add proxies when one needs them
		n["GameplayStatics.GetAllActorsOfClass"] = c =>
		{
			var cls = (c.Args[1] as KObject)?.Name;
			c.Out( 2, cls == null ? new List<object>() : c.Vm.Actors.Where( a => !a.Destroyed && a.IsA( cls ) ).Cast<object>().ToList() );
			return null;
		};
		n["Actor.K2_DestroyActor"] = c =>
		{
			if ( c.Self is BpInstance bi ) c.Vm.Destroy( bi );
			else c.Vm.Unbound["Actor.K2_DestroyActor on " + (c.Self?.ClassName ?? "None")] = c.Vm.Unbound.GetValueOrDefault( "Actor.K2_DestroyActor on " + (c.Self?.ClassName ?? "None") ) + 1;
			return null;
		};
		n["Actor.K2_GetRootComponent"] = c => c.Self is BpInstance bi && RootVar( bi.Class ) is { } root ? bi.Vars.GetValueOrDefault( root ) : null;

		// transforms: an actor's pose, a component's pose (the host binds it to its built object) and its @RelativeRotation
		n["Actor.K2_SetActorTransform"] = c =>
		{
			if ( c.Self is null ) return false;
			var t = c.Args[0] is float[] { Length: 10 } a ? (float[])a.Clone() : IdentityTransform();
			c.Self.Pose = () => t;
			c.Out( 2, new PropertyBag { StructName = "HitResult" } ); // shortcut: sweep is ignored (the B2 caller snaps a prop into a holder); the hit result stays empty
			return true;
		};
		n["SceneComponent.K2_GetComponentToWorld"] = c => (float[])PoseOf( c.Self ).Clone();
		n["SceneComponent.GetForwardVector"] = c => Rotate( PoseOf( c.Self )[..4], new[] { 1f, 0f, 0f } );
		// UBoxComponent::GetScaledBoxExtent: BoxExtent (template or placed; UE's default 32) times the component's world scale
		n["BoxComponent.GetScaledBoxExtent"] = c =>
		{
			var e = c.Self?.Vars.GetValueOrDefault( "BoxExtent" ) as float[] ?? new[] { 32f, 32f, 32f };
			var p = PoseOf( c.Self );
			return new[] { e[0] * p[7], e[1] * p[8], e[2] * p[9] };
		};
		n["SceneComponent.K2_SetRelativeRotation"] = c =>
		{
			if ( c.Self != null ) c.Self.Vars["RelativeRotation"] = (float[])Vec( c, 0 ).Clone();
			c.Out( 2, new PropertyBag { StructName = "HitResult" } );
			return null;
		};
		// USceneComponent::AddRelativeRotation: the delta applies in the parent's space (Delta * Current); AddLocalRotation would be Current * Delta
		n["SceneComponent.K2_AddRelativeRotation"] = c =>
		{
			if ( c.Self != null )
				c.Self.Vars["RelativeRotation"] = Rotator( QMul( Quat( Vec( c, 0 ) ), Quat( c.Self.Vars.GetValueOrDefault( "RelativeRotation" ) as float[] ?? new float[3] ) ) );
			c.Out( 2, new PropertyBag { StructName = "HitResult" } );
			return null;
		};

		// GetGameInstance: an unstarted mainGameInstance_C with its CDO values; @gamemode is story (0), the only mode the mount plays
		KObject instance = null;
		n["GameplayStatics.GetGameInstance"] = c =>
		{
			if ( instance != null ) return instance;
			try { instance = c.Vm.Spawn( c.Vm.Load( "VotV/Content/main/mainGameInstance" ), "gameInstance" ); }
			catch ( Exception ex ) { c.Vm.Log( $"[kismet] mainGameInstance unreadable ({ex.Message}); a bare game instance stands in" ); instance = new KObject { Name = "gameInstance", ClassName = "mainGameInstance_C" }; }
			instance.Vars["gamemode"] = (byte)0; // enum_gamemode story (docs/signals.md); the CDO holds 4 (sandbox) for the main menu
			return instance;
		};
	}

	/// <summary>RFC 4648 base64url without padding (no System.Convert/Encoding dependency).</summary>
	public static string Base64Url( byte[] b )
	{
		const string abc = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
		var chars = new List<char>();
		for ( var i = 0; i < b.Length; i += 3 )
		{
			var v = b[i] << 16 | (i + 1 < b.Length ? b[i + 1] << 8 : 0) | (i + 2 < b.Length ? b[i + 2] : 0);
			var count = Math.Min( 3, b.Length - i ) + 1;
			for ( var k = 0; k < count; k++ ) chars.Add( abc[(v >> (18 - 6 * k)) & 63] );
		}
		return new string( chars.ToArray() );
	}
}
