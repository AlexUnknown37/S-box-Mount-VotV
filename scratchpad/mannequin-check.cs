// Run in a private s&box host or loopback peer. Select a step in build/verification/mannequin/step.txt.
var output = @"C:\Users\alexi\.t3\projects\sbox-mounting\build\verification\mannequin";
var state = System.IO.File.ReadAllText( output + @"\step.txt" ).Trim();
var scene = Game.ActiveScene;
var local = scene.GetAllComponents<PlayerController>().Single( p => p.Active && !p.IsProxy );
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
object Call( object target, string method, params object[] args ) => target.GetType().GetMethod( method, flags ).Invoke( target, args );
var prop = scene.GetAllComponents<Votv.VotvPropMeta>().Single( m => m.ActorName == "prop_mannequin10_26" );
var walker = scene.GetAllComponents<Votv.VotvMannequin>().FirstOrDefault();
var system = scene.GetAllComponents<Votv.VotvPlayerSystem>().Single( s => !s.IsProxy );
var interact = system.GetType().GetProperty( "Interact", flags ).GetValue( system );
var ragdoll = system.GetType().GetProperty( "Ragdoll", flags ).GetValue( system );
Call( ragdoll, "Stop" );
Vector3 Forward( Votv.VotvMannequin w ) => w.WorldRotation * new Vector3( 0, -1, 0 );
bool Held( GameObject go ) => interact.GetType().GetProperty( "Held", flags ).GetValue( interact ) is Rigidbody body && body.GameObject == go;
async Task WaitFor( Func<bool> done, string message )
{
	for ( var i = 0; i < 80; i++ )
	{
		if ( done() ) return;
		await Task.Delay( 50, cancellationToken );
	}
	throw new Exception( message );
}
void Aim( Vector3 point ) => local.EyeAngles = Rotation.LookAt( point - local.EyePosition, Vector3.Up ).Angles();
async Task Shot( string name )
{
	var now = DateTime.UtcNow;
	Game.TakeScreenshot();
	const string shots = @"D:\_Games\Steam\steamapps\common\sbox\screenshots";
	string file = null;
	await WaitFor( () =>
	{
		file = System.IO.Directory.GetFiles( shots, "*.png" )
			.OrderByDescending( System.IO.File.GetLastWriteTimeUtc )
			.FirstOrDefault( path => System.IO.File.GetLastWriteTimeUtc( path ) >= now.AddSeconds( -.15 ) );
		return file is not null;
	}, "Screenshot file missing" );
	System.IO.File.Copy( file, output + "\\" + name + ".png", true );
}
Vector3 Floor( Vector3 at )
{
	var tr = scene.Trace.Ray( at + Vector3.Up * 24, at + Vector3.Down * 60 )
		.WithoutTags( "player", "votv-npc" ).Run();
	if ( !tr.Hit ) throw new Exception( $"Floor missing near {at}" );
	return tr.HitPosition;
}
void Place( Vector3 position, Vector3 view )
{
	local.WorldPosition = Floor( position ) + Vector3.Up * 2;
	local.Body.Velocity = Vector3.Zero;
	local.Transform.ClearInterpolation();
	Aim( view );
}
var stem = Networking.IsHost ? "host" : "client";
switch ( state )
{
	case "setup":
	{
		if ( !Networking.IsHost ) throw new Exception( "Host setup required" );
		var director = scene.GetAllComponents<Votv.VotvMannequinDirector>().Single();
		if ( walker.IsValid() ) walker.GameObject.Destroy();
		var active = scene.GetAllComponents<Votv.VotvPropMeta>().Where( m => m.ActorClass == "prop_mannequin_C" ).ToArray();
		var physical = active.Count( m => m.GetComponent<Rigidbody>() is { MotionEnabled: true } );
		if ( active.Length != 15 || physical != 14 ) throw new Exception( $"Expected 15 props / 14 rigidbodies, got {active.Length} / {physical}" );
		if ( !((bool)Call( director, "TrySpawn" )) ) throw new Exception( "No walker spawned from map markers" );
		walker = scene.GetAllComponents<Votv.VotvMannequin>().Single();
		break;
	}
	case "walk":
	{
		if ( !Networking.IsHost || !walker.IsValid() ) throw new Exception( "Host walker required" );
		// Find a flat, unobstructed lane near the base. The player looks away until the walker approaches.
		(Vector3 Start, Vector3 End) Lane()
		{
			foreach ( var seed in new[] { new Vector3( -170, -570, 2457 ), new Vector3( -260, 280, 2470 ),
				new Vector3( -105, 430, 2450 ) } )
			{
				foreach ( var yaw in new[] { 0f, 90f, 180f, 270f } )
				{
					try
					{
						var a = Floor( seed ) + Vector3.Up * 2;
						var b = Floor( a + Rotation.FromYaw( yaw ).Forward * 112 );
						if ( MathF.Abs( a.z - b.z ) > 5 ) continue;
						if ( scene.Trace.Ray( a + Vector3.Up * 36, b + Vector3.Up * 36 ).Radius( 12 )
							.WithoutTags( "player", "votv-npc" ).Run().Hit ) continue;
						return (a, b);
					}
					catch ( Exception ) { }
				}
			}
			throw new Exception( "No clear walker test lane near the base" );
		}
		var (start, other) = Lane();
		var approach = (other - start).WithZ( 0 ).Normal;
		walker.WorldPosition = start;
		walker.WorldRotation = Rotation.FromYaw( Rotation.LookAt( approach ).Yaw() + 42 );
		walker.Transform.ClearInterpolation();
		var body = walker.GetComponent<Rigidbody>();
		(body.Velocity, body.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
		Place( other, other + approach * 100 + Vector3.Up * 60 );
		await WaitFor( () => walker.PoseFrame > 0 && walker.WorldPosition.Distance( start ) > 20
			&& Vector3.Dot( Forward( walker ), (local.WorldPosition - walker.WorldPosition).WithZ( 0 ).Normal ) >= .85f,
			"Walker did not move and face the unseen player" );
		var direction = (local.WorldPosition - walker.WorldPosition).WithZ( 0 ).Normal;
		// A local camera observes the rendered pose while the player controller still looks away.
		var original = scene.Camera;
		var oldControl = local.UseCameraControls;
		var cameraObject = new GameObject( false, "Mannequin evidence camera" ) { NetworkMode = NetworkMode.Never };
		var camera = cameraObject.AddComponent<CameraComponent>();
		camera.FieldOfView = 65;
		camera.RenderExcludeTags.Add( "viewmodel" );
		var view = walker.WorldPosition + Vector3.Up * 30;
		camera.WorldPosition = view + direction * 67 + Rotation.LookAt( direction ).Right * 25;
		camera.WorldRotation = Rotation.LookAt( view - camera.WorldPosition );
		try
		{
			local.UseCameraControls = false;
			original.Enabled = false;
			cameraObject.Enabled = true;
			await Shot( "walking-host" );
		}
		finally
		{
			cameraObject.Destroy();
			original.Enabled = true;
			local.UseCameraControls = oldControl;
		}
		Aim( walker.WorldPosition + Vector3.Up * 49 );
		await WaitFor( () => walker.PoseFrame == 0, "Walker did not switch to standing when seen" );
		await Task.Delay( 400, cancellationToken );
		await Shot( "facing-host" );
		break;
	}
	case "hold":
	{
		Call( system, "SetMode", true );
		var body = prop.GetComponent<Rigidbody>();
		var start = body.WorldPosition;
		var aimTarget = body.PhysicsBody.IsValid() ? body.PhysicsBody.MassCenter : start + Vector3.Up * 35;
		object target = null;
		string lastSeen = "none";
		for ( int deg = 0; deg < 360 && target is null; deg += 45 )
		{
			var dir = Rotation.FromYaw( deg ).Forward;
			foreach ( var dist in new[] { 46f, 36f } )
			{
				try
				{
					Place( start + dir * dist, aimTarget );
					await Task.Delay( 150, cancellationToken );
					aimTarget = body.PhysicsBody.IsValid() ? body.PhysicsBody.MassCenter : body.WorldPosition + Vector3.Up * 35;
					Aim( aimTarget );
					target = Call( interact, "Find" );
					var aimed = target?.GetType().GetField( "Object", flags )?.GetValue( target ) as GameObject;
					lastSeen = aimed is null ? "null" : $"{aimed.Name} (canGrab={Call( interact, "CanGrab", target )})";
					if ( aimed == prop.GameObject ) break;
					target = null;
				}
				catch ( Exception ) { target = null; }
			}
		}
		if ( target is null || !((bool)Call( interact, "CanGrab", target )) )
			throw new Exception( $"Could not aim at or grab the placed mannequin (start={start}, massCenter={aimTarget}, lastSeen={lastSeen})" );
		Call( interact, "Grab", target );
		if ( !Held( prop.GameObject ) ) throw new Exception( "The VotV carry path did not take the mannequin" );
		if ( interact.GetType().GetProperty( "DragMass", flags )?.GetValue( interact ) is float drag && drag > 0 )
			throw new Exception( "The mannequin used heavy drag instead of hand carry" );
		Aim( local.EyePosition + local.EyeTransform.Forward * 100 + Vector3.Up * 30 );
		await WaitFor( () => body.WorldPosition.Distance( start ) > 6, "The selected mannequin was held but did not move" );
		await Shot( $"held-{stem}" );
		Call( interact, "Release" );
		break;
	}
	case "read":
		break;
	default:
		throw new Exception( "Unknown step: " + state );
}
return new
{
	Peer = stem,
	Prop = new { prop.ActorName, prop.GameObject.Id, Class = prop.ActorClass, Motion = prop.GetComponent<Rigidbody>()?.MotionEnabled },
	Walker = walker.IsValid() ? new
	{
		walker.GameObject.Id, walker.PoseFrame,
		Position = walker.WorldPosition.ToString(),
		Forward = Forward( walker ).ToString(),
		Clip = walker.GameObject.Children.Select( c => c.GetComponent<Votv.VotvAnimator>()?.AnimPath ).FirstOrDefault( p => p != null )
	} : null
};
