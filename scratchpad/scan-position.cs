var scene = Game.ActiveScene;
var recv = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var prop = recv.GetType().GetProperty( "Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( recv );
var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
var floor = scene.Trace.Ray( c.WorldPosition + Vector3.Up * 10, c.WorldPosition + Vector3.Down * 130 ).WithoutTags( "player" ).Run();
player.WorldPosition = c.WorldPosition.WithZ( floor.Hit ? floor.EndPosition.z + 3 : c.WorldPosition.z - 25 ) - c.WorldRotation.Forward * 30;
await Task.Delay( 850, cancellationToken );
if ( player.EyePosition.Distance( c.WorldPosition ) > 215 ) throw new Exception( $"Coordinates desk is out of reach at {player.EyePosition}" );
var before = State();
if ( before.Returns.Length != 3 ) throw new Exception( $"Expected one fixture return, got {before.Returns?.Length} with {string.Join( ",", before.Returns ?? Array.Empty<float>() )}; state size {recv.StateText?.Length}" );
var dx = before.Returns[0] - before.Center[0];
var sign = Math.Sign( dx );
for ( var n = 0; n < 3; n++ )
{
	c.SendCommand( $"target {n}" );
	await Task.Delay( 400, cancellationToken );
	if ( State().CoordTarget != n ) throw new Exception( $"Host did not select vertex {n}" );
	var watch = System.Diagnostics.Stopwatch.StartNew();
	while ( watch.Elapsed.TotalMilliseconds < Math.Abs( dx ) / 300 * 1000 )
	{
		c.SendCommand( $"steer {sign} 0" );
		await Task.Delay( 50, cancellationToken );
	}
	c.SendCommand( "steer 0 0" );
	await Task.Delay( 1650, cancellationToken );
}
var after = State();
var dist = new Vector2( after.Center[0], after.Center[1] ).Distance( new Vector2( before.Returns[0], before.Returns[1] ) );
if ( dist + before.Returns[2] >= after.Center[2] ) throw new Exception( $"Return not covered. Center {string.Join(",", after.Center)} at distance {dist}, vertices {string.Join(",", after.Vertices)}" );
return new { Networking.IsHost, Before = before.Center, After = after.Center, Signal = before.Returns, Distance = dist, AfterVertices = after.Vertices };

