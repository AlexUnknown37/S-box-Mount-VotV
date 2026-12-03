// Reads the coordinates console as this peer sees it.
var scene = Game.ActiveScene;
var receiver = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var s = (Votv.Signals.DeskState)receiver.GetType().GetProperty( "Desk", flags ).GetValue( receiver );
var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
return new { Networking.IsHost, s.CoordTarget, Vertices = s.Vertices.Select( v => MathF.Round( v ) ), View = s.View.Select( v => MathF.Round( v ) ), s.CoordCooldown,
	Focused = (bool)c.GetType().GetField( "focused", flags ).GetValue( c ), Log = s.CoordLog.TakeLast( 5 ) };
