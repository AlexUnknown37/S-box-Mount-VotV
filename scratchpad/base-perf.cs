// Run through sbox-cli on a private untitled_1 host. Poses are in s&box inches.
var runExperiments = false;
var scene = Game.ActiveScene;
var clock = scene.GetAllComponents<Votv.VotvDayNight>().Single();
var controllers = scene.GetAllComponents<PlayerController>().Where( x => x.UseCameraControls && !x.IsProxy ).ToArray();
var cameras = scene.GetAllComponents<CameraComponent>().Where( x => x.Enabled ).ToArray();
var oldCamera = scene.Camera;
var cameraObject = new GameObject( false, "Base benchmark camera" ) { NetworkMode = NetworkMode.Never };
var camera = cameraObject.AddComponent<CameraComponent>();
camera.FieldOfView = oldCamera.FieldOfView;
camera.ZFar = oldCamera.ZFar;
camera.ZNear = oldCamera.ZNear;
camera.Priority = 0;
var clockState = (clock.TimeOfDay, clock.DayNightEnabled);
var gpuWasEnabled = Sandbox.Diagnostics.GpuProfilerStats.Enabled;
var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
var profiler = typeof(Sandbox.Diagnostics.FrameStats).Assembly.GetType( "Sandbox.Diagnostics.Profiler" );
object Property( object o, string name ) => o.GetType().GetProperty( name, flags ).GetValue( o );
object[] ArrayProperty( object o, string name ) => ((System.Collections.IEnumerable)Property( o, name )).Cast<object>().ToArray();
double Median( System.Collections.Generic.IEnumerable<double> numbers )
{
	var sorted = numbers.Order().ToArray();
	return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
}

async Task<object> Profile()
{
	var task = (Task)profiler.GetMethod( "StartCapture", flags ).Invoke( null, new object[] { 1.0f, 4000000, true, false } );
	await task.WaitAsync( cancellationToken );
	var capture = Property( task, "Result" );
	var frames = ArrayProperty( capture, "Frames" ).Count( x => !(bool)Property( x, "Incomplete" ) );
	if ( frames == 0 ) throw new Exception( "Profiler captured no complete frames." );
	var sites = ArrayProperty( capture, "Sites" ).ToDictionary( x => Property( x, "Id" ), x => (string)Property( x, "Name" ) );
	var costs = ArrayProperty( capture, "Costs" ).Select( x => new {
		Name = sites[Property( x, "ScopeId" )], Ms = (double)Property( x, "InclusiveMs" ) / frames,
		Calls = (int)Property( x, "Calls" ) / (double)frames
	}).OrderByDescending( x => x.Ms ).ToArray();
	return new {
		Frames = frames, Dropped = Property( capture, "DroppedEvents" ), Limit = Property( capture, "EventLimitReached" ),
		Engine = costs.Where( x => x.Name.StartsWith( "Timings." ) ).ToArray(),
		Callbacks = costs.Where( x => x.Name.EndsWith( ".Update" ) || x.Name.EndsWith( ".FixedUpdate" ) || x.Name.Contains( "WorldPanel" ) ).ToArray(),
		GpuScopes = costs.Where( x => x.Name.StartsWith( "GPU." ) ).Take( 30 ).ToArray()
	};
}

async Task<object> Sample( string label, bool detail, Vector3 expected )
{
	await Task.Delay( 2900, cancellationToken );
	if ( scene.Camera != camera ) throw new Exception( $"Unexpected scene camera {scene.Camera?.GameObject.Name}" );
	var position = camera.WorldPosition;
	if ( position.Distance( expected ) > 1f || camera.View.Position.Distance( expected ) > 1f )
		throw new Exception( $"Requested camera {expected}, actual {position}, view {camera.View.Position}" );
	var local = scene.GetAllObjects( true ).Where( x => x.Active && x.WorldPosition.Distance( position ) <= 1000 ).ToArray();
	var models = scene.GetAllComponents<ModelRenderer>().Where( x => x.Active && x.WorldPosition.Distance( position ) <= 1000 ).ToArray();
	var nearbyLights = scene.GetAllComponents<Light>().Where( x => x.Active && x is PointLight or SpotLight && x.WorldPosition.Distance( position ) <= 1000 ).ToArray();
	var bodies = scene.GetAllComponents<Rigidbody>().Where( x => x.Active ).ToArray();
	var loose = bodies.Where( x => x.GetComponent<Votv.VotvPropMeta>() is not null ).ToArray();
	var nearbyBodies = bodies.Where( x => x.WorldPosition.Distance( position ) <= 1000 ).ToArray();
	var frameMs = new System.Collections.Generic.List<double>();
	var gpuMs = new System.Collections.Generic.List<double>();
	var drawCalls = new System.Collections.Generic.List<double>();
	var submitted = new System.Collections.Generic.List<double>();
	var maps = new System.Collections.Generic.List<double>();
	var lightViews = new System.Collections.Generic.List<double>();
	var awake = new System.Collections.Generic.List<int>();
	var watched = nearbyBodies.Where( x => x.MotionEnabled ).ToArray();
	var previous = watched.Select( x => x.Sleeping ).ToArray();
	var wakeNames = new System.Collections.Generic.HashSet<string>();
	int woke = 0;
	int fellAsleep = 0;
	int since = (int)RealTime.Now;
	while ( frameMs.Count < 5 )
	{
		await Task.Delay( 100, cancellationToken );
		for ( var i = 0; detail && i < watched.Length; i++ )
		{
			if ( !watched[i].IsValid() ) continue;
			bool sleeping = watched[i].Sleeping;
			if ( previous[i] && !sleeping )
			{
				woke++;
				wakeNames.Add( watched[i].GameObject.Name );
			}
			if ( !previous[i] && sleeping ) fellAsleep++;
			previous[i] = sleeping;
		}
		var now = (int)RealTime.Now;
		if ( now <= since ) continue;
		since = now;
		var stats = Sandbox.Diagnostics.FrameStats.Current;
		frameMs.Add( Sandbox.Diagnostics.PerformanceStats.LastSecond.FrameAvg );
		gpuMs.Add( Sandbox.Diagnostics.PerformanceStats.GpuFrametime );
		drawCalls.Add( stats.DrawCalls );
		submitted.Add( stats.ObjectsRendered );
		maps.Add( stats.ShadowMaps );
		lightViews.Add( stats.ShadowedLightsInView );
		awake.Add( nearbyBodies.Count( x => x.IsValid() && x.MotionEnabled && !x.Sleeping ) );
	}
	var passes = Sandbox.Diagnostics.GpuProfilerStats.Entries.Select( p => new { Path = p, Ms = Sandbox.Diagnostics.GpuProfilerStats.GetSmoothedDuration( p ) } )
		.Where( x => x.Ms >= .01f ).OrderByDescending( x => x.Ms ).ToArray();
	var timings = Sandbox.Diagnostics.PerformanceStats.Timings.GetMain().Select( t => new { t.Name, Ms = t.History.Take( 40 ).Average( f => f.TotalMs ) } ).ToArray();
	return new {
		Label = label, Position = position.ToString(), Screen = Screen.Size.ToString(), Focused = Application.IsFocused,
		FrameMs = Median( frameMs ), Fps = 1000 / Median( frameMs ),
		FrameSamples = frameMs, GpuMs = Median( gpuMs ), DrawCalls = Median( drawCalls ), SubmittedObjects = Median( submitted ),
		ShadowMaps = Median( maps ), ShadowedLightsInView = Median( lightViews ),
		Nearby = new { Models = models.Length, Casters = models.Count( x => x.RenderType != ModelRenderer.ShadowRenderType.Off ),
			Lights = nearbyLights.Length, Shadowed = nearbyLights.Count( x => x.Shadows ),
			Bodies = nearbyBodies.Length, Awake = awake, Woke = woke, FellAsleep = fellAsleep, WakeNames = wakeNames.Order().ToArray(),
			NetworkObjects = local.Count( x => x.NetworkMode == NetworkMode.Object ) },
		Scene = new { Bodies = bodies.Length, Awake = bodies.Count( x => x.IsValid() && x.MotionEnabled && !x.Sleeping ), Loose = loose.Length,
			LooseAwake = loose.Count( x => x.IsValid() && x.MotionEnabled && !x.Sleeping ),
			Panels = scene.GetAllComponents<WorldPanel>().Count(),
			ShownPanels = scene.GetAllComponents<WorldPanel>().Count( x => x.GetPanel()?.Style.Display != Sandbox.UI.DisplayMode.None ),
			NetworkObjects = scene.GetAllObjects( true ).Count( x => x.NetworkMode == NetworkMode.Object ) },
		Gpu = passes, Categories = timings, Profile = detail ? await Profile() : null
	};
}

try
{
	foreach ( var other in cameras ) other.Enabled = false;
	foreach ( var controller in controllers ) controller.UseCameraControls = false;
	cameraObject.Enabled = true;
	(clock.TimeOfDay, clock.DayNightEnabled) = (.5f, false);
	Sandbox.Diagnostics.GpuProfilerStats.Enabled = true;
	var insidePosition = new Vector3( -170, -570, 2516 );
	camera.WorldPosition = insidePosition;
	camera.WorldRotation = Rotation.From( new Angles( 3, -75, 0 ) );
	var inside = await Sample( "Signal room", !runExperiments, insidePosition );
	var experiments = new System.Collections.Generic.List<object>();
	if ( runExperiments )
	{
		var culler = scene.GetAllComponents<Votv.VotvLightCuller>().Single();
		var lamps = scene.GetAllComponents<Light>().Where( x => x.Active && x.Shadows && x is PointLight or SpotLight ).ToArray();
		var sun = scene.GetAllComponents<DirectionalLight>().Single();
		var sunShadows = sun.Shadows;
		var panels = scene.GetAllComponents<WorldPanel>().Where( x => x.Active ).ToArray();
		try
		{
			culler.Enabled = false;
			experiments.Add( await Sample( "Culler paused", false, insidePosition ) );
			foreach ( var lamp in lamps ) lamp.Shadows = false;
			experiments.Add( await Sample( "Culler paused and local shadows off", false, insidePosition ) );
			foreach ( var lamp in lamps ) lamp.Shadows = true;
			sun.Shadows = false;
			experiments.Add( await Sample( "Culler paused and sun shadows off", false, insidePosition ) );
			sun.Shadows = sunShadows;
			foreach ( var panel in panels ) panel.Enabled = false;
			experiments.Add( await Sample( "Culler paused and WorldPanels off", false, insidePosition ) );
		}
		finally
		{
			foreach ( var panel in panels ) if ( panel.IsValid() ) panel.Enabled = true;
			foreach ( var lamp in lamps ) if ( lamp.IsValid() ) lamp.Shadows = true;
			sun.Shadows = sunShadows;
			culler.Enabled = true;
		}
	}
	var outsidePosition = new Vector3( -260, 280, 2530 );
	camera.WorldPosition = outsidePosition;
	camera.WorldRotation = Rotation.From( new Angles( 3, -100, 0 ) );
	var outside = await Sample( "Base exterior", !runExperiments, outsidePosition );
	return new { Inside = inside, Outside = outside, Experiments = experiments };
}
finally
{
	cameraObject.Destroy();
	foreach ( var controller in controllers ) if ( controller.IsValid() ) controller.UseCameraControls = true;
	foreach ( var other in cameras ) if ( other.IsValid() ) other.Enabled = true;
	(clock.TimeOfDay, clock.DayNightEnabled) = clockState;
	Sandbox.Diagnostics.GpuProfilerStats.Enabled = gpuWasEnabled;
}
