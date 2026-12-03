var scene = Game.ActiveScene;
if ( !Networking.IsHost ) throw new Exception( "Run on the host" );
var receiver = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var sim = (Votv.Signals.SignalReceiver)receiver.GetType().GetProperty( "Simulation", flags | System.Reflection.BindingFlags.Public ).GetValue( receiver );
var s = sim.Snapshot();
if ( s.Slewing || s.Signal != null || s.PingStage > 0 ) throw new Exception( "Previous scan is still running" );
var sky = (System.Collections.IList)sim.GetType().GetField( "sky", flags ).GetValue( sim );
var type = sky.GetType().GetGenericArguments().Single();
var def = ((System.Collections.Generic.List<Votv.Signals.SignalDefinition>)sim.GetType().GetField( "catalog", flags ).GetValue( sim )).First( d => d.Name == "mars" );
var now = (float)sim.GetType().GetField( "clock", flags ).GetValue( sim );
bool movedWest = s.Center[0] > 6080;
var x = s.Center[0] + (movedWest ? -175 : 175);
var y = s.Center[1];
var clockwise = (s.Vertices[0]-s.Vertices[2])*(s.Vertices[1]-s.Vertices[5]) > (s.Vertices[1]-s.Vertices[3])*(s.Vertices[0]-s.Vertices[4]);
sky.Clear();
sim.GetType().GetField( "nextSpawn", flags ).SetValue( sim, now + 360 );
sky.Add( Activator.CreateInstance( type, new object[]
{
	def with { Size = .12f }, new System.Numerics.Vector2( x, y ), 25f, now + 240, 510f, 5f, .08f, .08f, clockwise
} ) );
var upgrades = sim.ExportUpgrades();
upgrades["drift"] = 16;
upgrades["detector"] = upgrades["detectorfreq"] = 16;
sim.ImportUpgrades( upgrades );
if ( !sim.HasModule( 31 ) ) sim.Plug( 0, 31 );
sim.DownloadPace = 100;
sim.Command( "Download", "frequency 500" );
sim.Command( "Download", "polarity 0" );
if ( s.FSweep ) sim.Command( "Download", "fsweep" );
if ( s.PSweep ) sim.Command( "Download", "psweep" );
sim.Command( "Download", "fstop" );
sim.Command( "Download", "pstop" );
var day = scene.GetAllComponents<Votv.VotvDayNight>().Single();
day.TimeOfDay = .5f;
day.DayNightEnabled = false;
return new { Target = new[] { x, y }, Winding = clockwise, s.Center, s.Vertices };

