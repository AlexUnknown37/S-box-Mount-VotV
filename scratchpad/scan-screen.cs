var scene = Game.ActiveScene;
var receiver = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var prop = receiver.GetType().GetProperty( "Desk", flags );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( receiver );
var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
if ( !c.Press( new() { Source = player, Ray = player.EyeTransform.ForwardRay } ) ) throw new Exception( "Cannot focus Coordinates" );
try
{
	var timer = System.Diagnostics.Stopwatch.StartNew();
	var shots = new System.Collections.Generic.List<string>();
	for ( var stage = 1; stage <= 3; stage++ )
	{
		while ( State().PingStage != stage && timer.Elapsed.TotalSeconds < 70 ) await Task.Delay( 70, cancellationToken );
		if ( State().PingStage != stage ) throw new Exception( $"Waited for ping stage {stage}" );
		await Task.Delay( 650, cancellationToken );
		var since = DateTime.UtcNow;
		Game.TakeScreenshot();
		await Task.Delay( 1100, cancellationToken );
		var file = System.IO.Directory.GetFiles( @"D:\_Games\Steam\steamapps\common\sbox\screenshots", "*.png" )
			.Where( f => System.IO.File.GetLastWriteTimeUtc( f ) >= since.AddSeconds( -.5 ) )
			.OrderByDescending( f => System.IO.File.GetLastWriteTimeUtc( f ) ).First();
		var dest = $@"C:\Users\alexi\.t3\projects\sbox-mounting\build\verification\scan-coordinate-stage-{stage}.png";
		System.IO.File.Copy( file, dest, true );
		shots.Add( dest );
	}
	return shots.ToArray();
}
finally { c.GetType().GetMethod( "Close", flags ).Invoke( c, null ); }
