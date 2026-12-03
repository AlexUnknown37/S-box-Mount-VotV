var scene = Game.ActiveScene;
var receiver = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var prop = receiver.GetType().GetProperty( "Desk", flags );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( receiver );
var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
var floor = scene.Trace.Ray( c.WorldPosition + Vector3.Up * 10, c.WorldPosition + Vector3.Down * 130 ).WithoutTags( "player" ).Run();
player.WorldPosition = c.WorldPosition.WithZ( floor.Hit ? floor.EndPosition.z + 3 : c.WorldPosition.z - 25 ) - c.WorldRotation.Forward * 30;
await Task.Delay( 700, cancellationToken );
player.EyeAngles = Rotation.LookAt( c.WorldPosition - player.EyePosition, Vector3.Up ).Angles();
if ( !c.Press( new() { Source = player, Ray = player.EyeTransform.ForwardRay } ) ) throw new Exception( "Cannot focus Coordinates" );
try
{
	await Task.Delay( 1000, cancellationToken );
	c.SendCommand( "quick" );
	for ( var i = 0; i < 10 && State().QuickSeconds <= 0; i++ ) await Task.Delay( 90, cancellationToken );
	var quick = State();
	if ( quick.QuickArrows?.Length != 3 || quick.QuickSeconds <= 0 || !quick.CoordLog.Any( line => line.Contains( "Error [2]" ) ) )
		throw new Exception( "Quick scan did not show the remaining target and log a miss" );
	var since = DateTime.UtcNow;
	Game.TakeScreenshot();
	c.SendCommand( "quick" );
	await Task.Delay( 1000, cancellationToken );
	var file = System.IO.Directory.GetFiles( @"D:\_Games\Steam\steamapps\common\sbox\screenshots", "*.png" )
		.Where( f => System.IO.File.GetLastWriteTimeUtc( f ) >= since.AddSeconds( -.5 ) )
		.OrderByDescending( f => System.IO.File.GetLastWriteTimeUtc( f ) ).First();
	var dest = @"C:\Users\alexi\.t3\projects\sbox-mounting\build\verification\scan-coordinate-quick.png";
	System.IO.File.Copy( file, dest, true );
	if ( !State().CoordLog.Any( line => line.Contains( "Cooldown error" ) ) ) throw new Exception( "Quick scan bypassed cooldown" );
	await Task.Delay( 2550, cancellationToken );
	if ( State().QuickArrows?.Length != 0 || State().CoordCooldown <= 0 ) throw new Exception( "Arrow lifetime and cooldown should differ" );
	return new { Networking.IsHost, quick.QuickSeconds, quick.CoordCooldown, Log = State().CoordLog, Screenshot = dest };
}
finally { c.GetType().GetMethod( "Close", flags ).Invoke( c, null ); }
