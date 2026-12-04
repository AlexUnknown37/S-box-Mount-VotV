using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using static Votv.Unreal.KismetVm;

namespace Votv.Unreal;

// Batch 3 (interaction feedback): hit results, text and strings, DataTable rows, selects and rotator math, component
// collision state, bounds and materials. Pure: no scene. The host (VotvKismetShims.B3) wraps the ones with a visible effect.
public static partial class KismetLib
{
	/// <summary>
	/// An FHitResult as the VM keeps it: a PropertyBag with UE's member names. Default-constructed it is FHitResult::Init
	/// (all zero, Time 1); BreakHitResult reads a missing member as that default.
	/// </summary>
	public static PropertyBag HitResult( KObject actor = null, KObject component = null, float[] location = null, float[] normal = null, float[] start = null, float[] end = null )
	{
		var hit = new PropertyBag { StructName = "HitResult" };
		if ( actor == null && component == null && location == null ) return hit;
		var (a, b) = (start ?? new float[3], end ?? new float[3]);
		var loc = location ?? new float[3];
		var travel = Sub3( b, a );
		var reach = MathF.Sqrt( Dot3( travel, travel ) );
		var dist = MathF.Sqrt( Dot3( Sub3( loc, a ), Sub3( loc, a ) ) );
		hit["bBlockingHit"] = true;
		hit["Time"] = reach > 0 ? Math.Clamp( dist / reach, 0, 1 ) : 0f;
		hit["Distance"] = dist;
		hit["Location"] = (float[])loc.Clone();
		hit["ImpactPoint"] = (float[])loc.Clone();
		hit["Normal"] = (float[])(normal ?? new float[3]).Clone();
		hit["ImpactNormal"] = (float[])(normal ?? new float[3]).Clone();
		hit["TraceStart"] = (float[])a.Clone();
		hit["TraceEnd"] = (float[])b.Clone();
		hit["Actor"] = actor;
		hit["Component"] = component;
		hit["Item"] = -1; // INDEX_NONE: a static mesh hit has no instance item
		hit["FaceIndex"] = -1; // the trace does not ask for face indices
		return hit;
	}

	/// <summary>
	/// FNumberFormattingOptions applied the way FText::AsNumber does for the en culture VotV ships with: rounding to
	/// MaximumFractionalDigits (ERoundingMode), integral digits padded to the minimum and cut to the maximum, trailing
	/// fraction zeros trimmed to the minimum, "," groups of three.
	/// </summary>
	// shortcut: always the en/invariant separators (",", "."); FText uses the player's culture, so a German VotV would show "1.234,5"; pass a culture when a non-English VotV matters
	public static string FormatNumber( double value, int rounding, bool alwaysSign, bool grouping, int minIntegral, int maxIntegral, int minFractional, int maxFractional )
	{
		if ( double.IsNaN( value ) || double.IsInfinity( value ) ) return value.ToString( CultureInfo.InvariantCulture );
		maxFractional = Math.Clamp( maxFractional, 0, 15 );
		minFractional = Math.Clamp( minFractional, 0, maxFractional );
		var d = (decimal)Math.Clamp( value, -7.9e27, 7.9e27 );
		var scale = 1m;
		for ( var i = 0; i < maxFractional; i++ ) scale *= 10;
		var x = d * scale;
		var t = decimal.Truncate( x );
		var frac = Math.Abs( x - t );
		var away = Math.Sign( x );
		x = rounding switch
		{
			1 => frac >= 0.5m ? t + away : t, // HalfFromZero
			2 => frac > 0.5m ? t + away : t, // HalfToZero
			3 => frac > 0 ? t + away : t, // FromZero
			4 => t, // ToZero
			5 => decimal.Floor( x ), // ToNegativeInfinity
			6 => decimal.Ceiling( x ), // ToPositiveInfinity
			_ => frac > 0.5m || frac == 0.5m && decimal.Remainder( t, 2 ) != 0 ? t + away : t, // HalfToEven
		};
		var negative = x < 0;
		var digits = decimal.Truncate( Math.Abs( x ) ).ToString( CultureInfo.InvariantCulture ).PadLeft( maxFractional + 1, '0' );
		var (integral, fraction) = (digits[..^maxFractional], digits[^maxFractional..]);
		integral = integral.TrimStart( '0' );
		if ( integral.Length < Math.Max( 0, minIntegral ) ) integral = integral.PadLeft( Math.Max( 0, minIntegral ), '0' );
		if ( maxIntegral > 0 && integral.Length > maxIntegral ) integral = integral[^maxIntegral..];
		fraction = fraction.TrimEnd( '0' );
		if ( fraction.Length < minFractional ) fraction = fraction.PadRight( minFractional, '0' );
		if ( grouping )
			for ( var i = integral.Length - 3; i > 0; i -= 3 ) integral = integral.Insert( i, "," );
		var body = fraction.Length > 0 ? integral + "." + fraction : integral;
		if ( body.Length == 0 ) body = "0";
		return (negative ? "-" : alwaysSign ? "+" : "") + body;
	}

	/// <summary>
	/// FText::Format with named arguments (FFormatArgumentData): "{name}" takes the argument's value, a backtick escapes
	/// the next character, and a name with no argument stays as written. Int and Float format like FText::AsNumber.
	/// </summary>
	// shortcut: argument modifiers ("{n}|plural(one=..,other=..)", "|gender", "|hpp") are kept as plain text; add them when a VotV pattern uses one
	public static string FormatText( string pattern, List<object> args )
	{
		var named = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var a in args ?? new List<object>() )
		{
			if ( a is not PropertyBag b || b.Get<object>( "ArgumentName" ) is not { } name ) continue;
			// EFormatArgumentType: Int, UInt, Float, Double, Text, Gender
			named[name.ToString()] = I( b.GetValueOrDefault( "ArgumentValueType" ) ) switch
			{
				0 or 1 => FormatNumber( I( b.GetValueOrDefault( "ArgumentValueInt" ) ), 0, false, true, 1, 324, 0, 3 ),
				2 or 3 => FormatNumber( F( b.GetValueOrDefault( "ArgumentValueFloat" ) ), 0, false, true, 1, 324, 0, 3 ),
				4 => b.GetValueOrDefault( "ArgumentValue" )?.ToString() ?? "",
				_ => "",
			};
		}
		var sb = new System.Text.StringBuilder();
		pattern ??= "";
		for ( var i = 0; i < pattern.Length; i++ )
		{
			var ch = pattern[i];
			if ( ch == '`' && i + 1 < pattern.Length ) { sb.Append( pattern[++i] ); continue; }
			var close = ch == '{' ? pattern.IndexOf( '}', i + 1 ) : -1;
			if ( close > i && named.TryGetValue( pattern[(i + 1)..close], out var v ) ) { sb.Append( v ); i = close; continue; }
			sb.Append( ch );
		}
		return sb.ToString();
	}

	/// <summary>KismetInputLibrary.Key_GetDisplayName: EKeys' display text for the keys VotV reads (digits, numpad), else the key name.</summary>
	// shortcut: only the number row, numpad and a few symbols have their EKeys display text; any other key shows its FName (letters match)
	public static string KeyDisplayName( string key ) => key switch
	{
		"One" => "1", "Two" => "2", "Three" => "3", "Four" => "4", "Five" => "5", "Six" => "6", "Seven" => "7", "Eight" => "8", "Nine" => "9", "Zero" => "0",
		"Add" => "Num +", "Subtract" => "Num -", "Multiply" => "Num *", "Divide" => "Num /", "Decimal" => "Num .",
		"Hyphen" => "-", "Equals" => "=", "SpaceBar" => "Space Bar", "BackSpace" => "Backspace",
		_ when key != null && key.StartsWith( "NumPad", StringComparison.Ordinal ) && KeyDisplayName( key[6..] ) is { Length: 1 } digit => "Num " + digit,
		_ => key ?? "None",
	};

	/// <summary>FString::Find as KismetStringLibrary.FindSubstring calls it (StartPosition -1: from the start, or from the end).</summary>
	public static int FindSubstring( string s, string sub, bool useCase, bool fromEnd, int start )
	{
		s ??= "";
		sub ??= "";
		var cmp = useCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		if ( !fromEnd ) return s.IndexOf( sub, start < 0 ? 0 : Math.Min( start, Math.Max( 0, s.Length - 1 ) ), cmp );
		var from = start < 0 || start >= s.Length ? s.Length : start;
		var len = Math.Max( 1, sub.Length ); // UE: the search steps back at least one character
		for ( var i = from - len; i >= 0; i-- )
			if ( string.Compare( s, i, sub, 0, sub.Length, cmp ) == 0 ) return i;
		return -1;
	}

	/// <summary>FCString::IsNumeric: an optional sign, then digits with at most one '.'; empty is false.</summary>
	public static bool IsNumeric( string s )
	{
		if ( string.IsNullOrEmpty( s ) ) return false;
		var i = s[0] is '-' or '+' ? 1 : 0;
		var dot = false;
		for ( ; i < s.Length; i++ )
		{
			if ( s[i] == '.' ) { if ( dot ) return false; dot = true; }
			else if ( s[i] is < '0' or > '9' ) return false;
		}
		return true;
	}

	/// <summary>FCString::Atoi (MSVC _wtoi): leading space, a sign, digits up to the first non-digit; out of range clamps.</summary>
	public static int Atoi( string s )
	{
		s ??= "";
		var i = 0;
		while ( i < s.Length && char.IsWhiteSpace( s[i] ) ) i++;
		var neg = i < s.Length && s[i] == '-';
		if ( i < s.Length && s[i] is '-' or '+' ) i++;
		long v = 0;
		for ( ; i < s.Length && s[i] is >= '0' and <= '9'; i++ ) v = Math.Min( v * 10 + (s[i] - '0'), 1L << 32 );
		return (int)Math.Clamp( neg ? -v : v, int.MinValue, int.MaxValue );
	}

	/// <summary>ECollisionEnabled by name (template BodyInstance.CollisionEnabled or a known collision profile).</summary>
	static byte CollisionByName( string s ) => s switch
	{
		null => 255,
		_ when s.EndsWith( "NoCollision" ) => 0,
		_ when s.EndsWith( "QueryOnly" ) => 1,
		_ when s.EndsWith( "PhysicsOnly" ) => 2,
		_ when s.EndsWith( "QueryAndPhysics" ) => 3,
		_ => 255,
	};

	/// <summary>
	/// UPrimitiveComponent::GetCollisionEnabled: the last SetCollisionEnabled, else the template's BodyInstance (its
	/// CollisionEnabled, or a profile VotV's DefaultEngine.ini gives one), else the class default: a shape component's
	/// OverlapAllDynamic profile is QueryOnly, every other primitive's BlockAllDynamic is QueryAndPhysics.
	/// </summary>
	// shortcut: placed per-instance BodyInstance overrides are not read (templates only); read the map's component exports when a placed collision override matters
	public static byte CollisionEnabled( KObject comp )
	{
		if ( comp?.Vars.GetValueOrDefault( "CollisionEnabled" ) is byte set ) return set;
		if ( comp?.Vars.GetValueOrDefault( "BodyInstance" ) is PropertyBag body )
		{
			var profile = body.Get<string>( "CollisionProfileName" );
			var fromProfile = profile switch
			{
				"NoCollision" => (byte)0,
				"OverlapAll" or "OverlapAllDynamic" or "IgnoreOnlyPawn" or "OverlapOnlyPawn" or "Spectator" or "CharacterMesh" or "Trigger" or "UI" or "WaterBodyCollision" => (byte)1,
				null or "Custom" => (byte)255,
				_ => (byte)3,
			};
			if ( fromProfile != 255 ) return fromProfile;
			if ( CollisionByName( body.Get<object>( "CollisionEnabled" )?.ToString() ) is var named and not 255 ) return named;
		}
		return comp != null && comp.IsA( "ShapeComponent" ) ? (byte)1 : (byte)3;
	}

	/// <summary>A component's collision responses as the VM tracks them: 32 ECollisionResponse bytes, 255 = never set by bytecode.</summary>
	public static byte[] Responses( KObject comp ) => comp?.Vars.GetValueOrDefault( "@Responses" ) as byte[];

	static void RegisterB3( KismetVm vm )
	{
		var n = vm.Natives;
		void M( string name, KNative f ) => n["KismetMathLibrary." + name] = f;
		void Str( string name, KNative f ) => n["KismetStringLibrary." + name] = f;
		static string S( KCall c, int i ) => c.Args[i]?.ToString() ?? "";

		// ---- hit results ----
		// UGameplayStatics::BreakHitResult(Hit, out bBlockingHit, bInitialOverlap, Time, Distance, Location, ImpactPoint, Normal,
		// ImpactNormal, PhysMat, HitActor, HitComponent, HitBoneName, HitItem, ElementIndex, FaceIndex, TraceStart, TraceEnd)
		n["GameplayStatics.BreakHitResult"] = c =>
		{
			var h = c.Args[0] as PropertyBag ?? new PropertyBag();
			object V( string k, object def ) => h.TryGetValue( k, out var v ) && v != null ? v : def;
			float[] Vec3( string k ) => V( k, null ) is float[] { Length: >= 3 } v ? (float[])v.Clone() : new float[3];
			var outs = new object[]
			{
				null, B( V( "bBlockingHit", false ) ), B( V( "bStartPenetrating", false ) ), F( V( "Time", 1f ) ), F( V( "Distance", 0f ) ),
				Vec3( "Location" ), Vec3( "ImpactPoint" ), Vec3( "Normal" ), Vec3( "ImpactNormal" ), V( "PhysMaterial", null ), V( "Actor", null ),
				V( "Component", null ), V( "BoneName", "None" ), I( V( "Item", 0 ) ), (byte)I( V( "ElementIndex", 0 ) ), I( V( "FaceIndex", 0 ) ),
				Vec3( "TraceStart" ), Vec3( "TraceEnd" ),
			};
			for ( var i = 1; i < outs.Length; i++ ) c.Out( i, outs[i] );
			return null;
		};

		// ---- DataTable rows ----
		// UDataTableFunctionLibrary::GetDataTableRowFromName: true and the row when the table has it; a missing row returns
		// false and leaves OutRow as it was (a function's fresh local: the row struct's defaults)
		var tables = new Dictionary<string, Dictionary<string, PropertyBag>>( StringComparer.OrdinalIgnoreCase );
		n["DataTableFunctionLibrary.GetDataTableRowFromName"] = c =>
		{
			if ( c.Args[0] is not KAsset table || c.Args[1] is not string row ) return false;
			if ( !tables.TryGetValue( table.Path, out var rows ) )
			{
				rows = new Dictionary<string, PropertyBag>( StringComparer.OrdinalIgnoreCase );
				try
				{
					var pkg = c.Vm.Open( PakPath( table.Path ) );
					foreach ( var (name, bag) in WorldReader.DataTableRows( pkg ) ) rows.TryAdd( name, c.Vm.Resolve( pkg, bag ) as PropertyBag );
				}
				catch ( Exception ex ) { c.Vm.Log( $"[kismet] {table.Path}: DataTable unreadable ({ex.Message}); every row is missing" ); }
				tables[table.Path] = rows;
			}
			if ( !rows.TryGetValue( row, out var found ) || found == null ) return false;
			c.Out( 2, found );
			return true;
		};

		// ---- text and strings ----
		n["KismetTextLibrary.Format"] = c => FormatText( S( c, 0 ), c.Args[1] as List<object> );
		// UKismetTextLibrary::Conv_FloatToText(Value, RoundingMode, bAlwaysSign, bUseGrouping, MinIntegral, MaxIntegral, MinFractional, MaxFractional)
		n["KismetTextLibrary.Conv_FloatToText"] = c => FormatNumber( F( c.Args[0] ), I( c.Arg<object>( 1, 0 ) ), B( c.Arg<object>( 2, false ) ), B( c.Arg<object>( 3, true ) ),
			I( c.Arg<object>( 4, 1 ) ), I( c.Arg<object>( 5, 324 ) ), I( c.Arg<object>( 6, 0 ) ), I( c.Arg<object>( 7, 3 ) ) );
		// UKismetSystemLibrary::GetDisplayName in a cooked game: a component's readable name ("Owner.Component", which a
		// KComponent's Name already is), else the object's name (an asset's, an actor's export name); None gives ""
		// shortcut: recalled UE 4.27 (GetReadableName for components), not checked against the engine; VotV only parses asset names (trashBitsPile mesh suffixes) and prints the rest
		n["KismetSystemLibrary.GetDisplayName"] = c => c.Args[0] is KObject o ? o.Name ?? "" : "";
		Str( "Contains", c => FindSubstring( S( c, 0 ), S( c, 1 ), B( c.Arg<object>( 2, false ) ), B( c.Arg<object>( 3, false ) ), -1 ) >= 0 );
		Str( "FindSubstring", c => FindSubstring( S( c, 0 ), S( c, 1 ), B( c.Arg<object>( 2, false ) ), B( c.Arg<object>( 3, false ) ), I( c.Arg<object>( 4, -1 ) ) ) );
		Str( "Left", c => { var s = S( c, 0 ); return s[..Math.Clamp( I( c.Args[1] ), 0, s.Length )]; } );
		Str( "RightChop", c => { var s = S( c, 0 ); return s[Math.Clamp( I( c.Args[1] ), 0, s.Length )..]; } );
		Str( "IsNumeric", c => IsNumeric( S( c, 0 ) ) );
		Str( "Conv_StringToInt", c => Atoi( S( c, 0 ) ) );
		// LowEntry RegexReplace(String, Pattern, Replacement): every match of the (ICU) pattern becomes the literal replacement
		// shortcut: .NET's regex dialect stands in for ICU's (identical for VotV's literal "Num "); a bad pattern returns the string unchanged
		var patterns = new Dictionary<string, Regex>();
		n["LowEntryExtendedStandardLibrary.RegexReplace"] = c =>
		{
			var (s, pattern, replacement) = (S( c, 0 ), S( c, 1 ), S( c, 2 ));
			if ( !patterns.TryGetValue( pattern, out var rx ) )
			{
				try { rx = new Regex( pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds( 50 ) ); }
				catch ( ArgumentException ) { c.Vm.Log( $"[kismet] RegexReplace: bad pattern '{pattern}', string unchanged" ); rx = null; }
				patterns[pattern] = rx;
			}
			try { return rx == null ? s : rx.Replace( s, _ => replacement ); }
			catch ( RegexMatchTimeoutException ) { return s; }
		};
		n["KismetInputLibrary.Key_GetDisplayName"] = c => KeyDisplayName( (c.Args[0] as PropertyBag)?.Get<string>( "KeyName" ) );

		// ---- selects, conversions, enums ----
		M( "SelectString", c => B( c.Args[2] ) ? S( c, 0 ) : S( c, 1 ) );
		M( "SelectInt", c => B( c.Args[2] ) ? I( c.Args[0] ) : I( c.Args[1] ) );
		M( "SelectVector", c => (float[])Vec( c, B( c.Args[2] ) ? 0 : 1 ).Clone() );
		M( "Conv_BoolToByte", c => B( c.Args[0] ) ? (byte)1 : (byte)0 );
		M( "Multiply_IntFloat", c => I( c.Args[0] ) * F( c.Args[1] ) );
		M( "Multiply_VectorVector", c => { var (a, b) = (Vec( c, 0 ), Vec( c, 1 )); return new[] { a[0] * b[0], a[1] * b[1], a[2] * b[2] }; } );
		M( "Divide_VectorFloat", c => F( c.Args[1] ) == 0 ? new float[3] : Mul3( Vec( c, 0 ), 1 / F( c.Args[1] ) ) ); // UE: divide by zero warns and gives zero
		// UKismetMathLibrary::RandomRotator(bRoll): FRand for Yaw, then Pitch, then Roll (0 unless bRoll), each * 360
		M( "RandomRotator", c =>
		{
			var yaw = (float)c.Vm.Rng.NextDouble() * 360;
			var pitch = (float)c.Vm.Rng.NextDouble() * 360;
			return new[] { pitch, yaw, B( c.Args[0] ) ? (float)c.Vm.Rng.NextDouble() * 360 : 0f };
		} );
		// UKismetMathLibrary::RLerp: A + Alpha * (B - A) per axis, unnormalised; bShortestPath slerps the quaternions instead
		M( "RLerp", c =>
		{
			var (a, b, t) = (Vec( c, 0 ), Vec( c, 1 ), F( c.Args[2] ));
			if ( !B( c.Args[3] ) ) return Add3( a, Mul3( Sub3( b, a ), t ) );
			var (qa, qb) = (Quat( a ), Quat( b ));
			var dot = qa[0] * qb[0] + qa[1] * qb[1] + qa[2] * qb[2] + qa[3] * qb[3];
			var sign = dot < 0 ? -1f : 1f;
			dot = MathF.Abs( dot );
			float s0, s1;
			if ( dot < 0.9999f ) { var omega = MathF.Acos( dot ); var inv = 1 / MathF.Sin( omega ); (s0, s1) = (MathF.Sin( (1 - t) * omega ) * inv, MathF.Sin( t * omega ) * inv); }
			else (s0, s1) = (1 - t, t);
			s1 *= sign;
			var q = new[] { s0 * qa[0] + s1 * qb[0], s0 * qa[1] + s1 * qb[1], s0 * qa[2] + s1 * qb[2], s0 * qa[3] + s1 * qb[3] };
			var len = MathF.Sqrt( q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3] );
			return Rotator( new[] { q[0] / len, q[1] / len, q[2] / len, q[3] / len } );
		} );
		// UKismetNodeHelperLibrary::GetEnumeratorValueFromIndex: the enum's value at that index (UEnum::Names order); no enum gives INDEX_NONE
		n["KismetNodeHelperLibrary.GetEnumeratorValueFromIndex"] = c =>
		{
			if ( c.Args[0] is not KAsset e ) return (byte)255;
			var i = I( c.Args[1] );
			// shortcut: UE asserts on an index past the enum; here it gives INDEX_NONE as uint8
			return c.Vm.EnumValues( e.Path ) is { } names && i >= 0 && i < names.Length ? (byte)names[i].Value : (byte)255;
		};
		n["KismetSystemLibrary.SetStructurePropertyByName"] = c => SetByName( c, Copy( c.Args[2] ) );

		// ---- actors ----
		// AActor::GetDistanceTo: distance between the two actors' locations; None gives 0
		n["Actor.GetDistanceTo"] = c => c.Args[0] is KObject o ? MathF.Sqrt( Dot3( Sub3( PoseOf( c.Self )[4..7], PoseOf( o )[4..7] ), Sub3( PoseOf( c.Self )[4..7], PoseOf( o )[4..7] ) ) ) : 0f;
		// AActor::GetParentActor: the owner of the ChildActorComponent that spawned it; no translated actor is a child actor (see Actor.IsChildActor)
		n["Actor.GetParentActor"] = _ => null;

		// ---- component state: collision, transform, bounds, materials, particles ----
		n["PrimitiveComponent.SetCollisionEnabled"] = c => { if ( c.Self != null ) c.Self.Vars["CollisionEnabled"] = (byte)Math.Clamp( I( c.Args[0] ), 0, 3 ); return null; };
		n["PrimitiveComponent.GetCollisionEnabled"] = c => CollisionEnabled( c.Self );
		n["PrimitiveComponent.SetCollisionObjectType"] = c => { if ( c.Self != null ) c.Self.Vars["@ObjectType"] = (byte)I( c.Args[0] ); return null; };
		// SetCollisionResponseToAllChannels(NewResponse) / ToChannel(Channel, NewResponse): ECR_Ignore 0, Overlap 1, Block 2
		n["PrimitiveComponent.SetCollisionResponseToAllChannels"] = c =>
		{
			if ( c.Self != null ) c.Self.Vars["@Responses"] = Enumerable.Repeat( (byte)Math.Clamp( I( c.Args[0] ), 0, 2 ), 32 ).ToArray();
			return null;
		};
		n["PrimitiveComponent.SetCollisionResponseToChannel"] = c =>
		{
			var ch = I( c.Args[0] );
			if ( c.Self == null || ch is < 0 or >= 32 ) return null;
			if ( Responses( c.Self ) is not { } r ) c.Self.Vars["@Responses"] = r = Enumerable.Repeat( (byte)255, 32 ).ToArray();
			r[ch] = (byte)Math.Clamp( I( c.Args[1] ), 0, 2 );
			return null;
		};
		n["SceneComponent.SetRelativeScale3D"] = c => { if ( c.Self != null ) c.Self.Vars["RelativeScale3D"] = (float[])Vec( c, 0 ).Clone(); return null; };
		// USceneComponent::K2_AddWorldOffset: the world delta in the attach parent's space added to RelativeLocation; the
		// parent's rotation and scale come from the component's world pose with its own relative rotation and scale taken out
		// shortcut: a parent with non-uniform scale and a rotation in between is approximated; sweep is ignored (lib_C.updateCollision's 1 cm nudge never sweeps)
		n["SceneComponent.K2_AddWorldOffset"] = c =>
		{
			c.Out( 2, new PropertyBag { StructName = "HitResult" } );
			if ( c.Self == null ) return null;
			var pose = PoseOf( c.Self );
			var rel = c.Self.Vars.GetValueOrDefault( "RelativeRotation" ) as float[] ?? new float[3];
			var relScale = c.Self.Vars.GetValueOrDefault( "RelativeScale3D" ) as float[] ?? new[] { 1f, 1f, 1f };
			var qr = Quat( rel );
			var parent = QMul( pose[..4], new[] { -qr[0], -qr[1], -qr[2], qr[3] } );
			var local = Rotate( new[] { -parent[0], -parent[1], -parent[2], parent[3] }, Vec( c, 0 ) );
			for ( var i = 0; i < 3; i++ ) { var s = pose[7 + i] / (relScale[i] == 0 ? 1 : relScale[i]); local[i] /= s == 0 ? 1 : s; }
			c.Self.Vars["RelativeLocation"] = Add3( c.Self.Vars.GetValueOrDefault( "RelativeLocation" ) as float[] ?? new float[3], local );
			return null;
		};
		// UKismetSystemLibrary::GetComponentBounds(Component, out Origin, out BoxExtent, out SphereRadius). Headless: the
		// component's location and its box extent if it has one; the host measures the built object.
		n["KismetSystemLibrary.GetComponentBounds"] = c =>
		{
			var pose = PoseOf( c.Args[0] as KObject );
			var e = (c.Args[0] as KObject)?.Vars.GetValueOrDefault( "BoxExtent" ) is float[] { Length: 3 } be ? new[] { be[0] * pose[7], be[1] * pose[8], be[2] * pose[9] } : new float[3];
			c.Out( 1, pose[4..7] );
			c.Out( 2, e );
			c.Out( 3, MathF.Sqrt( Dot3( e, e ) ) );
			return null;
		};
		// UPrimitiveComponent::GetMaterials on a static mesh: one entry per mesh material slot, OverrideMaterials winning
		n["PrimitiveComponent.GetMaterials"] = c =>
		{
			var result = c.Self?.Vars.GetValueOrDefault( "StaticMesh" ) is KAsset mesh ? MeshSlots( c.Vm, mesh ).ToList() : new List<object>();
			if ( c.Self?.Vars.GetValueOrDefault( "OverrideMaterials" ) is List<object> over )
				for ( var i = 0; i < over.Count && i < result.Count; i++ ) if ( over[i] != null ) result[i] = over[i];
			return result;
		};
		// UParticleSystemComponent::SetTemplate keeps the new template (upd compares @Template); the host shows it
		n["ParticleSystemComponent.SetTemplate"] = c => { if ( c.Self != null ) c.Self.Vars["Template"] = c.Args[0]; return null; };
	}
}
