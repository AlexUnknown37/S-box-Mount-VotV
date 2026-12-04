using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>A cooked TimelineTemplate (a Blueprint timeline node): its float and event tracks and the generated names it drives.</summary>
public sealed class KTimelineTemplate
{
	public string Variable, Direction, Update, Finished;
	public float Length;
	public bool Loop, AutoPlay;
	public (string Property, RichCurveData Curve)[] Floats;
	public (string Function, float[] Times)[] Events;
	/// <summary>Vector and LinearColor tracks: not run yet (bp-census reports them as an unsupported feature).</summary>
	public int OtherTracks;

	public static KTimelineTemplate Read( UnrealPackage pkg, PropertyBag t )
	{
		RichCurveData Curve( object r ) => r is ObjectRef { Index: > 0 } o
			? CurveReader.FromBag( PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[o.Index - 1] ) ).Struct( "FloatCurve" ) )
			: new RichCurveData( Array.Empty<RichCurveKey>() ); // shortcut: external curve assets (bIsExternalCurve, an import) read as empty; load the package when a target uses one
		var tl = new KTimelineTemplate
		{
			Variable = t.Get<string>( "VariableName" ), Direction = t.Get<string>( "DirectionPropertyName" ),
			Update = t.Get<string>( "UpdateFunctionName" ), Finished = t.Get<string>( "FinishedFunctionName" ),
			Length = t.Get( "TimelineLength", 5f ), Loop = t.Get( "bLoop", false ), AutoPlay = t.Get( "bAutoPlay", false ),
			Floats = t.Array( "FloatTracks" ).OfType<PropertyBag>().Select( f => (f.Get<string>( "PropertyName" ), Curve( f.Get<object>( "CurveFloat" ) )) ).ToArray(),
			Events = t.Array( "EventTracks" ).OfType<PropertyBag>().Select( e => (e.Get<string>( "FunctionName" ), Curve( e.Get<object>( "CurveKeys" ) ).Keys.Select( k => k.Time ).ToArray()) ).ToArray(),
			OtherTracks = t.Array( "VectorTracks" ).Count + t.Array( "LinearColorTracks" ).Count,
		};
		if ( t.Get<string>( "LengthMode" )?.EndsWith( "TL_LastKeyFrame" ) == true )
			tl.Length = tl.Floats.SelectMany( f => f.Curve.Keys ).Select( k => k.Time ).Concat( tl.Events.SelectMany( e => e.Times ) ).DefaultIfEmpty( 0 ).Max();
		return tl;
	}
}

/// <summary>A timeline component of one instance (UTimelineComponent / FTimeline): a playhead over its template's tracks.</summary>
public sealed class KTimeline : KObject
{
	public readonly BpInstance Owner;
	public readonly KTimelineTemplate T;
	public float Position;
	public bool Playing, Reverse;

	public KTimeline( BpInstance owner, KTimelineTemplate t ) { (Owner, T) = (owner, t); Name = $"{owner.Name}.{t.Variable}"; ClassName = "TimelineComponent"; }
}

public sealed partial class KismetVm
{
	readonly List<KTimeline> _playing = new();
	public int PlayingTimelines => _playing.Count;

	/// <summary>UTimelineComponent.Play (forward from the playhead), Reverse, PlayFromStart and SetNewTime.</summary>
	public void TimelinePlay( KTimeline t, bool reverse, bool fromStart = false )
	{
		if ( fromStart ) SetPlaybackPosition( t, 0, false );
		(t.Reverse, t.Playing) = (reverse, true);
		if ( t.T.OtherTracks > 0 ) Once( "tltracks:" + t.Owner.Class.Name + t.T.Variable, $"[kismet] {t.Owner.Class.Name}.{t.T.Variable}: vector/color tracks are not run" );
		if ( !_playing.Contains( t ) ) _playing.Add( t );
	}

	/// <summary>SetNewTime: moves the playhead and runs Update without firing event tracks, as FTimeline::SetNewTime does.</summary>
	public void TimelineSetTime( KTimeline t, float time ) => SetPlaybackPosition( t, time, false );

	/// <summary>
	/// FTimeline::SetPlaybackPosition as UE 4.27 orders it: the direction and float track properties are written, then the
	/// event tracks between the old and new playhead fire (when asked), then the Update function runs. Forward fires keys in
	/// [old, new) and reverse in (new, old]; KINDA_SMALL_NUMBER past the end (forward) or below 0 (reverse) makes that key
	/// fire too. So PlayFromStart fires a key at 0 on the first tick, and ReverseFromEnd a key at the length.
	/// </summary>
	// shortcut: recalled UE 4.27 bounds (FTimeline::SetPlaybackPosition), not checked against the engine source
	void SetPlaybackPosition( KTimeline t, float position, bool fireEvents )
	{
		var old = t.Position;
		t.Position = position;
		var o = t.Owner;
		if ( o.Faulted ) return;
		if ( t.T.Direction != null ) o.Vars[t.T.Direction] = (byte)(t.Reverse ? 1 : 0); // ETimelineDirection: Forward 0, Backward 1
		foreach ( var (prop, curve) in t.T.Floats ) if ( prop != null ) o.Vars[prop] = curve.Evaluate( position );
		if ( fireEvents )
		{
			const float kindaSmall = 1e-4f;
			var (min, max) = t.Reverse ? (position == 0 ? -kindaSmall : position, old) : (old, position == t.T.Length ? position + kindaSmall : position);
			foreach ( var (fn, times) in t.T.Events )
				foreach ( var k in times )
					if ( t.Reverse ? k > min && k <= max : k >= min && k < max ) Call( o, fn );
		}
		if ( !string.IsNullOrEmpty( t.T.Update ) ) Call( o, t.T.Update );
	}

	/// <summary>
	/// FTimeline::TickTimeline: the playhead moves by dt (backwards in reverse). Strictly past the end (below 0 in reverse) a
	/// looping timeline plays to the end firing events, jumps to the start without them (Update runs for both) and wraps the
	/// rest; a non-looping one stops at the end and runs Finished after that last update.
	/// </summary>
	void TickTimelines( float dt )
	{
		foreach ( var t in _playing.ToList() )
		{
			if ( !t.Playing || t.Owner.Faulted ) { _playing.Remove( t ); continue; }
			var len = t.T.Length;
			var delta = t.Reverse ? -dt : dt;
			var next = t.Position + delta;
			var finished = false;
			if ( delta > 0 ? next > len : next < 0 )
			{
				if ( t.T.Loop )
				{
					SetPlaybackPosition( t, t.Reverse ? 0 : len, true );
					SetPlaybackPosition( t, t.Reverse ? len : 0, false );
					if ( len <= 0 ) next = 0;
					else if ( t.Reverse ) while ( next < 0 ) next += len;
					else while ( next > len ) next -= len;
				}
				else { next = t.Reverse ? 0 : len; t.Playing = false; finished = true; }
			}
			SetPlaybackPosition( t, next, true );
			if ( !t.Playing ) _playing.Remove( t );
			if ( finished && !string.IsNullOrEmpty( t.T.Finished ) ) Call( t.Owner, t.T.Finished );
		}
	}

	/// <summary>
	/// A begin/end overlap on an instance's component: runs every function the class chain binds to that component's
	/// OnComponentBeginOverlap / OnComponentEndOverlap (ComponentDelegateBinding). Returns how many ran.
	/// </summary>
	public int Overlap( BpInstance inst, string component, KObject other, bool begin, KObject otherComponent = null )
	{
		var count = 0;
		var del = begin ? "OnComponentBeginOverlap" : "OnComponentEndOverlap";
		var comp = inst.Vars.GetValueOrDefault( component ) as KObject;
		foreach ( var c in inst.Class.Chain() )
			foreach ( var (bc, bd, fn) in c.Bindings )
			{
				if ( bc != component || bd != del || inst.Faulted ) continue;
				count++;
				if ( begin ) Call( inst, fn, comp, other, otherComponent, 0, false, new PropertyBag { StructName = "HitResult" } );
				else Call( inst, fn, comp, other, otherComponent, 0 );
			}
		return count;
	}

	/// <summary>
	/// Host hook for FinishSpawningActor: places a deferred-spawned object (its <see cref="KObject.Pose"/> set) and returns
	/// the spawned actor or null. Unset (headless), every spawn is counted as unbound.
	/// </summary>
	public Func<KObject, KObject, KObject> OnSpawn;
	/// <summary>Deferred spawns finished so far, in order (kismet-test reads them).</summary>
	public readonly List<KObject> Spawned = new();

	internal KObject FinishSpawn( KObject pending, KObject spawner )
	{
		if ( pending == null ) return null;
		Spawned.Add( pending );
		if ( OnSpawn != null ) return OnSpawn( pending, spawner );
		var key = "spawn " + pending.ClassName;
		Unbound[key] = Unbound.GetValueOrDefault( key ) + 1;
		return pending;
	}
}
