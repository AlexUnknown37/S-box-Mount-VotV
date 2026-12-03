var scene = Game.ActiveScene;
var recv = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var prop = recv.GetType().GetProperty( "Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( recv );
var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var before = State();
if ( before.CoordCooldown > .1f ) await Task.Delay( (int)(before.CoordCooldown * 1000) + 500, cancellationToken );
c.SendCommand( "bringkey 0" );
await Task.Delay( 1000, cancellationToken );
var after = State();
if ( after.CoordTarget != before.CoordTarget || Math.Abs( after.Vertices[0] - before.View[0] ) > .15f
	|| Math.Abs( after.Vertices[1] - before.View[1] ) > .15f || after.CoordCooldown is < 10 or > 15 )
	throw new Exception( $"Wrong bring result: cursor {after.CoordTarget}, vertex 0 {after.Vertices[0]}/{after.Vertices[1]}, cooldown {after.CoordCooldown}" );
c.SendCommand( "bringkey 1" );
await Task.Delay( 400, cancellationToken );
if ( Math.Abs( State().Vertices[2] - after.Vertices[2] ) > .15f || State().CoordLog.Last() != "Cooldown error" )
	throw new Exception( "Second bring ignored the cooldown" );
return new { Networking.IsHost, after.CoordTarget, after.CoordCooldown, after.Vertices, before.View };
