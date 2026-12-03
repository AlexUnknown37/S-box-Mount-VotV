// Host: frames of the coordinates screen at rest, in each ping stage, in the result hold and during a quick scan.
var scene = Game.ActiveScene;
var receiver = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var prop = receiver.GetType().GetProperty( "Desk", flags );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( receiver );
var sim = (Votv.Signals.SignalReceiver)receiver.GetType().GetProperty( "Simulation", flags | System.Reflection.BindingFlags.Public ).GetValue( receiver );
// Five returns around the view, with different lives, so the quick scan has something to point at.
var sky = (System.Collections.IList)sim.GetType().GetField( "sky", flags ).GetValue( sim );
var type = sky.GetType().GetGenericArguments().Single();
var def = ((System.Collections.Generic.List<Votv.Signals.SignalDefinition>)sim.GetType().GetField( "catalog", flags ).GetValue( sim )).First( d => d.Name == "mars" );
var now = (float)sim.GetType().GetField( "clock", flags ).GetValue( sim );
var s0 = State();
sky.Clear();
sim.GetType().GetField( "nextSpawn", flags ).SetValue( sim, now + 600 );
var spots = new (float X, float Y, float Life)[] { (-5800, -500, 480), (-5000, 900, 330), (-3200, 1300, 150), (-1500, 2900, 300), (4600, -700, 420) };
foreach ( var spot in spots )
	sky.Add( Activator.CreateInstance( type, new object[] { def with { Size = .12f }, new System.Numerics.Vector2( s0.Center[0] + spot.X, s0.Center[1] + spot.Y ), 25f, now + spot.Life, 510f, 5f, .08f, .08f, true } ) );
var day = scene.GetAllComponents<Votv.VotvDayNight>().Single();
day.TimeOfDay = .5f;
day.DayNightEnabled = false;

var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
var floor = scene.Trace.Ray( c.WorldPosition + Vector3.Up * 10, c.WorldPosition + Vector3.Down * 130 ).WithoutTags( "player" ).Run();
player.WorldPosition = c.WorldPosition.WithZ( floor.Hit ? floor.EndPosition.z + 3 : c.WorldPosition.z - 25 ) - c.WorldRotation.Forward * 30;
await Task.Delay( 700, cancellationToken );
player.EyeAngles = Rotation.LookAt( c.WorldPosition - player.EyePosition, Vector3.Up ).Angles();
if ( !c.Press( new() { Source = player, Ray = player.EyeTransform.ForwardRay } ) ) throw new Exception( "Cannot focus Coordinates" );
var tag = System.IO.File.Exists( @"C:\Users\alexi\.t3\projects\sbox-mounting\scratchpad\coord-shots.tag" ) ? System.IO.File.ReadAllText( @"C:\Users\alexi\.t3\projects\sbox-mounting\scratchpad\coord-shots.tag" ).Trim() : "after";
var shots = new System.Collections.Generic.List<string>();
var pending = new System.Collections.Generic.List<(string Name, DateTime Since)>();
void Shot( string name ) { pending.Add( (name, DateTime.UtcNow) ); Game.TakeScreenshot(); }
float T() { var s = State(); return s.PingTotal > 0 ? 11 * (1 - s.Ping / s.PingTotal) : 0; }
async Task Until( Func<bool> done, float seconds, string what )
{
	var timer = System.Diagnostics.Stopwatch.StartNew();
	while ( !done() ) { if ( timer.Elapsed.TotalSeconds > seconds ) throw new Exception( "Waited for " + what ); await Task.Delay( 30, cancellationToken ); }
}
try
{
	await Task.Delay( 1800, cancellationToken );
	Shot( "idle" );
	await Task.Delay( 1300, cancellationToken );
	c.SendCommand( "ping" );
	await Until( () => State().PingStage == 1 && T() / 6 > .45f, 30, "outer" ); Shot( "stage1" );
	await Until( () => State().PingStage == 2 && (T() - 6) / 3 > .5f, 30, "inner" ); Shot( "stage2" );
	await Until( () => State().PingStage == 3 && (T() - 9) / 2 > .55f, 30, "wave" ); Shot( "stage3" );
	await Until( () => State().PingStage == 4, 30, "hold" ); await Task.Delay( 250, cancellationToken ); Shot( "hold" );
	await Until( () => State().PingStage == 0, 10, "ping end" );
	await Task.Delay( 1300, cancellationToken );
	c.SendCommand( "quick" );
	await Until( () => State().QuickSeconds > 0, 5, "quick scan" );
	await Task.Delay( 500, cancellationToken ); Shot( "quick" );
	await Task.Delay( 1500, cancellationToken );
	var files = System.IO.Directory.GetFiles( @"D:\_Games\Steam\steamapps\common\sbox\screenshots", "*.png" ).OrderBy( f => System.IO.File.GetLastWriteTimeUtc( f ) ).ToArray();
	foreach ( var (name, since) in pending )
	{
		var file = files.First( f => System.IO.File.GetLastWriteTimeUtc( f ) >= since.AddSeconds( -.3 ) );
		var dest = $@"C:\Users\alexi\.t3\projects\sbox-mounting\build\verification\coord-ours\{tag}-{name}.png";
		System.IO.File.Copy( file, dest, true );
		shots.Add( dest );
	}
	var end = State();
	return new { Shots = shots, end.PingTotal, Arrows = end.QuickArrows, Log = end.CoordLog.TakeLast( 6 ) };
}
finally { c.GetType().GetMethod( "Close", flags ).Invoke( c, null ); }
