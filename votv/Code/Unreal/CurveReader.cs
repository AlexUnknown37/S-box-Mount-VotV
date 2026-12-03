using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Votv.Unreal;

/// <summary>
/// Evaluates UE 4.27 FRichCurve channels (Constant, Linear, Cubic Hermite) from CurveFloat, CurveVector,
/// and CurveLinearColor assets straight out of the pak.
/// </summary>
public sealed class RichCurveData
{
	public RichCurveKey[] Keys { get; }
	public float DefaultValue { get; }

	public RichCurveData( RichCurveKey[] keys, float defaultValue = 0f )
	{
		Keys = keys ?? Array.Empty<RichCurveKey>();
		DefaultValue = defaultValue;
	}

	public float Evaluate( float time )
	{
		var n = Keys.Length;
		if ( n == 0 ) return DefaultValue;
		if ( n == 1 || time <= Keys[0].Time ) return Keys[0].Value;
		if ( time >= Keys[n - 1].Time ) return Keys[n - 1].Value;

		int hi = 1;
		while ( hi < n && Keys[hi].Time < time ) hi++;
		var a = Keys[hi - 1];
		var b = Keys[hi];
		var dt = b.Time - a.Time;
		if ( dt <= 1e-6f ) return a.Value;
		var alpha = (time - a.Time) / dt;

		// ERichCurveInterpMode: 0 = Linear, 1 = Constant, 2 = Cubic
		if ( a.InterpMode == 1 ) return a.Value;
		if ( a.InterpMode == 0 ) return a.Value + (b.Value - a.Value) * alpha;

		// Cubic Hermite spline matching UE4 FRichCurve::Eval
		var t2 = alpha * alpha;
		var t3 = t2 * alpha;
		var h00 = 2f * t3 - 3f * t2 + 1f;
		var h10 = t3 - 2f * t2 + alpha;
		var h01 = -2f * t3 + 3f * t2;
		var h11 = t3 - t2;
		return h00 * a.Value + h10 * (a.LeaveTangent * dt) + h01 * b.Value + h11 * (b.ArriveTangent * dt);
	}
}

public sealed class LinearColorCurve
{
	public RichCurveData R { get; init; }
	public RichCurveData G { get; init; }
	public RichCurveData B { get; init; }
	public RichCurveData A { get; init; }

	public (float R, float G, float B, float A) Evaluate( float time ) =>
		(R.Evaluate( time ), G.Evaluate( time ), B.Evaluate( time ), A.Evaluate( time ));
}

public static class CurveReader
{
	static readonly ConditionalWeakTable<UnrealPak, Dictionary<string, object>> Cache = new();

	public static RichCurveData FromBag( PropertyBag bag, float fallback = 0f )
	{
		if ( bag is null ) return new RichCurveData( Array.Empty<RichCurveKey>(), fallback );
		var def = bag.Get( "DefaultValue", fallback );
		var keys = bag.Array( "Keys" ).OfType<RichCurveKey>().OrderBy( k => k.Time ).ToArray();
		return new RichCurveData( keys, def );
	}

	public static RichCurveData ReadFloat( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "CurveFloat" );
		if ( export is null ) return null;
		var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
		return FromBag( bag.Struct( "FloatCurve" ) );
	}

	public static RichCurveData[] ReadVector( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "CurveVector" );
		if ( export is null ) return null;
		var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
		return new[]
		{
			FromBag( bag.Struct( "FloatCurves" ) ),
			FromBag( bag.Struct( "FloatCurves[1]" ) ),
			FromBag( bag.Struct( "FloatCurves[2]" ) ),
		};
	}

	public static LinearColorCurve ReadLinearColor( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "CurveLinearColor" );
		if ( export is null ) return null;
		var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
		return new LinearColorCurve
		{
			R = FromBag( bag.Struct( "FloatCurves" ) ),
			G = FromBag( bag.Struct( "FloatCurves[1]" ) ),
			B = FromBag( bag.Struct( "FloatCurves[2]" ) ),
			A = FromBag( bag.Struct( "FloatCurves[3]" ), 1f ),
		};
	}

	static string PakPath( string gamePath ) =>
		gamePath.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ? "VotV/Content/" + gamePath[6..] : gamePath;

	public static LinearColorCurve TryReadColor( UnrealPak pak, string gamePath )
	{
		if ( pak is null || string.IsNullOrWhiteSpace( gamePath ) ) return null;
		var map = Cache.GetOrCreateValue( pak );
		lock ( map )
		{
			if ( map.TryGetValue( gamePath, out var cached ) ) return cached as LinearColorCurve;
			LinearColorCurve curve = null;
			try { curve = ReadLinearColor( new UnrealPackage( pak, PakPath( gamePath ) ) ); }
			catch { }
			map[gamePath] = curve;
			return curve;
		}
	}

	public static RichCurveData TryReadFloat( UnrealPak pak, string gamePath )
	{
		if ( pak is null || string.IsNullOrWhiteSpace( gamePath ) ) return null;
		var map = Cache.GetOrCreateValue( pak );
		lock ( map )
		{
			if ( map.TryGetValue( gamePath, out var cached ) ) return cached as RichCurveData;
			RichCurveData curve = null;
			try { curve = ReadFloat( new UnrealPackage( pak, PakPath( gamePath ) ) ); }
			catch { }
			map[gamePath] = curve;
			return curve;
		}
	}
}
