var def = new Votv.Signals.SignalDefinition( "fixture", 1, .1f, 15, 3, 5, false, Array.Empty<string>() );
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
Votv.Signals.SignalReceiver NewReceiver() => new( new System.Collections.Generic.List<Votv.Signals.SignalDefinition> { def }, new Random( 1234 ) );
void Return( Votv.Signals.SignalReceiver sim, float radius, bool clockwise, Votv.Signals.SignalDefinition data )
{
	var sky = (System.Collections.IList)sim.GetType().GetField( "sky", flags ).GetValue( sim );
	var source = sky.GetType().GetGenericArguments().Single();
	var p = sim.Snapshot().Center;
	sky.Add( Activator.CreateInstance( source, new object[] { data, new System.Numerics.Vector2( p[0], p[1] ), radius, 240f, 510f, 5f, .08f, .08f, clockwise } ) );
}
void Expect( Votv.Signals.SignalReceiver sim, string line )
{
	var log = sim.Snapshot().CoordLog;
	if ( !log.Last().Contains( line ) ) throw new Exception( $"Expected '{line}', saw {string.Join( " | ", log )}" );
}
var empty = NewReceiver();
empty.Command( "Coordinates", "quick" );
Expect( empty, "Error [2]" );
var invalid = NewReceiver();
Return( invalid, 25, true, null );
invalid.Command( "Coordinates", "quick" );
Expect( invalid, "Error [3]" );
var reversed = NewReceiver();
Return( reversed, 25, false, def );
reversed.Command( "Coordinates", "quick" );
Expect( reversed, "Error [4]" );
var weak = NewReceiver();
Return( weak, 300, true, def );
weak.Command( "Coordinates", "quick" );
Expect( weak, "Error [6]" );
if ( !weak.Snapshot().CoordLog.Any( l => l.Contains( "Signal failure||Probability:" ) ) )
	throw new Exception( "Overlapping miss did not show the probability" );
var broken = NewReceiver();
broken.Towers[1].Broken = true;
broken.Command( "Coordinates", "ping" );
Expect( broken, "Coordinate radar error" );
broken.Command( "Coordinates", "bringkey 1" );
Expect( broken, "Coordinate radar communication error" );
var hit = NewReceiver();
Return( hit, 25, true, def );
hit.Command( "Coordinates", "ping" );
var duration = hit.Snapshot().PingTotal;
if ( Math.Abs( duration - 13.75f ) > .01f ) throw new Exception( $"Stock ping duration {duration:F3} != 13.75s" );
hit.Command( "Coordinates", "target" );
if ( hit.Snapshot().CoordTarget != 3 ) throw new Exception( "Cursor unlocked mid-ping" );
var stages = new System.Collections.Generic.HashSet<int>();
for ( var i = 0; i < 1400; i++ )
{
	hit.Tick( .01f );
	stages.Add( hit.Snapshot().PingStage );
}
if ( !stages.SetEquals( new[] { 1, 2, 3, 4 } ) || hit.Snapshot().Signal != null )
	throw new Exception( "Ping phases or download handoff were incorrect" );
Expect( hit, "Successful ping" );
var setActive = hit.GetType().GetMethod( "SetDishesActive", flags );
setActive.Invoke( hit, new object[] { true } );
if ( hit.Snapshot().Signal != null ) throw new Exception( "An active dish let the download form" );
setActive.Invoke( hit, new object[] { false } );
if ( hit.Snapshot().Signal != "fixture" ) throw new Exception( "Final stop did not form the download" );
return new { Duration = duration, Stages = stages.Order(), Checked = new[] { "no overlap", "invalid object", "wrong winding", "overlap miss", "tower failure", "input lock", "download handoff" } };
