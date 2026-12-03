var scene = Game.ActiveScene;
var recv = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var prop = recv.GetType().GetProperty( "Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( recv );
var desk = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
if ( player.EyePosition.Distance( desk.WorldPosition ) > 215 ) throw new Exception( $"Coordinates desk is out of reach at {player.EyePosition}" );
var expectedYaw = -State().View[0] / Votv.Signals.SignalReceiver.SkyWidth * 360 - 90;
float Delta( float from, float to ) => Math.Abs( MathF.IEEERemainder( to - from, 360 ) );
var dishes = scene.GetAllComponents<Votv.VotvDish>().Where( d => d.Antenna.IsValid() )
	.OrderByDescending( d => Delta( d.WorldRotation.Yaw(), expectedYaw ) ).Take( 2 ).ToArray();
if ( dishes.Length != 2 ) throw new Exception( "Missing reflectors" );
var initial = dishes.Select( d => (d.WorldRotation.Yaw(), d.WorldRotation.Inverse * d.Antenna.WorldRotation) ).ToArray();
var cameras = Networking.IsHost ? scene.GetAllComponents<CameraComponent>().Where( c => c.Enabled ).ToArray() : Array.Empty<CameraComponent>();
var oldControl = player.UseCameraControls;
GameObject go = null;
CameraComponent camera = null;
if ( Networking.IsHost )
{
	var oldCamera = scene.Camera ?? throw new Exception( "Host scene has no camera" );
	go = new GameObject( false, "Scan evidence camera" ) { NetworkMode = NetworkMode.Never };
	camera = go.AddComponent<CameraComponent>();
	camera.FieldOfView = 61;
	camera.ZFar = oldCamera.ZFar;
	camera.ZNear = oldCamera.ZNear;
}
var images = new System.Collections.Generic.List<object>();
var screenshotDir = @"D:\_Games\Steam\steamapps\common\sbox\screenshots";
async Task Shot( int index, string phase )
{
	var d = dishes[index];
	var target = d.Antenna.WorldPosition + Vector3.Up * 85;
	// Keep each of the three photos at a fixed world pose around its dish.
	camera.WorldPosition = target + Rotation.FromYaw( initial[index].Item1 + 45 ).Forward * 1150 + Vector3.Up * 375;
	camera.WorldRotation = Rotation.LookAt( target - camera.WorldPosition, Vector3.Up );
	await Task.Delay( 650, cancellationToken );
	var since = DateTime.UtcNow;
	Game.TakeScreenshot();
	await Task.Delay( 1200, cancellationToken );
	var file = System.IO.Directory.GetFiles( screenshotDir, "*.png" ).Where( f => System.IO.File.GetLastWriteTimeUtc( f ) >= since.AddSeconds( -.5 ) )
		.OrderByDescending( f => System.IO.File.GetLastWriteTimeUtc( f ) ).FirstOrDefault();
	if ( file == null ) throw new Exception( "No screenshot written" );
	var destination = $@"C:\Users\alexi\.t3\projects\sbox-mounting\build\verification\scan-{(Networking.IsHost ? "host" : "client")}-{d.Callsign.ToLowerInvariant()}-{phase}.png";
	System.IO.File.Copy( file, destination, true );
	images.Add( new { d.Callsign, Phase = phase, Yaw = d.WorldRotation.Yaw(), Reflector = (d.WorldRotation.Inverse * d.Antenna.WorldRotation).Angles().ToString(), File = destination } );
}
try
{
	if ( Networking.IsHost )
	{
		player.UseCameraControls = false;
		foreach ( var c in cameras ) c.Enabled = false;
		go.Enabled = true;
		for ( var n = 0; n < 2; n++ ) await Shot( n, "before" );
	}
	desk.SendCommand( "ping" );
	var stages = new System.Collections.Generic.HashSet<int>();
	var watch = System.Diagnostics.Stopwatch.StartNew();
	while ( watch.Elapsed.TotalSeconds < 35 && !State().Slewing )
	{
		stages.Add( State().PingStage );
		await Task.Delay( 80, cancellationToken );
	}
	if ( !State().Slewing || !new[] { 1, 2, 3 }.All( stages.Contains ) )
		throw new Exception( $"No full ping: stages {string.Join(",", stages)}, log {string.Join(" | ", State().CoordLog)}" );
	if ( State().Signal != null ) throw new Exception( "Download formed before dishes stopped" );
	await Task.Delay( 1150, cancellationToken );
	desk.SendCommand( "ping" );
	await Task.Delay( 550, cancellationToken );
	if ( !State().CoordLog.Any( x => x.Contains( "Error code [1]" ) ) ) throw new Exception( "Active-dish ping was accepted" );
	if ( Networking.IsHost )
	{
		for ( var n = 0; n < 2; n++ )
		{
			var d = dishes[n];
			while ( Delta( initial[n].Item1, d.WorldRotation.Yaw() ) < 10 && watch.Elapsed.TotalSeconds < 60 )
				await Task.Delay( 100, cancellationToken );
			if ( Delta( initial[n].Item1, d.WorldRotation.Yaw() ) < 10 ) throw new Exception( $"No yaw on {d.Callsign}" );
			var beforePitch = (d.WorldRotation.Inverse * d.Antenna.WorldRotation).Angles().roll;
			if ( Delta( beforePitch, initial[n].Item2.Angles().roll ) > .2 ) throw new Exception( $"Pitch moved before yaw completed on {d.Callsign}" );
			await Shot( n, "mid-yaw" );
		}
	}
	while ( (State().Slewing || State().Signal == null) && watch.Elapsed.TotalSeconds < 95 )
		await Task.Delay( 200, cancellationToken );
	if ( State().Slewing || State().Signal != "mars" ) throw new Exception( $"Download did not form: {State().PingStatus}, {State().Signal}" );
	if ( Networking.IsHost )
		for ( var n = 0; n < 2; n++ ) await Shot( n, "after" );
	var state = State();
	return new { Networking.IsHost, PingStages = stages.Order().ToArray(), state.Signal, state.Azimuth, state.Elevation, state.CoordLog,
		Poses = dishes.Select( d => new { d.Callsign, Yaw = d.WorldRotation.Yaw(), Reflector = (d.WorldRotation.Inverse * d.Antenna.WorldRotation).Angles().ToString() } ), Images = images };
}
finally
{
	go?.Destroy();
	foreach ( var c in cameras ) if ( c.IsValid() ) c.Enabled = true;
	player.UseCameraControls = oldControl;
}

