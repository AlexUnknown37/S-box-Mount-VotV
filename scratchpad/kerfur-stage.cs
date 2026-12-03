// Kerfur rig and power-cable checks. The step to run is the text of scratchpad/kerfur.step:
//   setup rig rest aim held plug tether soft pullout   (host)      read   (either peer)      clientcarry clientunplug   (client)
// Screenshots go to build/verification/kerfur/. The socket picked by "setup" is remembered in scratchpad/kerfur.socket.
var repo = @"C:\Users\alexi\.t3\projects\sbox-mounting";
var step = System.IO.File.ReadAllText( repo + @"\scratchpad\kerfur.step" ).Trim();
var scene = Game.ActiveScene;
var all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
var who = Networking.IsHost ? "host" : "client";
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
var kerfur = scene.GetAllComponents<Votv.VotvKerfur>().FirstOrDefault();
var omega = scene.GetAllComponents<Votv.VotvKerfurOmega>().FirstOrDefault();
Votv.VotvPowerCord Cord() => kerfur.IsValid() ? Votv.VotvPowerCord.ForAppliance( kerfur.GameObject ) : null;
object Call( object target, string name, params object[] args ) => target.GetType().GetMethod( name, all ).Invoke( target, args );
float R( float v ) => MathF.Round( v, 1 );
string V( Vector3 v ) => $"{v.x:0},{v.y:0},{v.z:0}";

// ---- the socket and the spot in front of it
Votv.VotvPowerSocket socket = null;
Vector3 dir = default, spot = default;
var socketFile = repo + @"\scratchpad\kerfur.socket";
Vector3 Floor( Vector3 at ) { var tr = scene.Trace.Ray( at + Vector3.Up * 30, at + Vector3.Down * 90 ).WithoutTags( "player", "votv-npc" ).Run(); return tr.Hit ? tr.EndPosition : at; }
if ( step != "setup" )
{
	var parts = System.IO.File.ReadAllText( socketFile ).Trim().Split( '|' );
	socket = Votv.VotvPowerSocket.Find( scene, parts[0] ) ?? throw new Exception( "Socket " + parts[0] + " not found" );
	dir = new Vector3( float.Parse( parts[1] ), float.Parse( parts[2] ), 0 );
	spot = Floor( socket.SocketPosition + dir * 64 );
}
Vector3 right = default;
void Sides() => right = Rotation.LookAt( dir, Vector3.Up ).Right;
Sides();

// ---- evidence camera and screenshots
GameObject camGo = null;
CameraComponent cam = null;
CameraComponent[] oldCams = null;
var oldControl = player.UseCameraControls;
void CamOn()
{
	if ( camGo != null ) return;
	var old = scene.Camera;
	camGo = new GameObject( false, "Evidence camera" ) { NetworkMode = NetworkMode.Never };
	cam = camGo.AddComponent<CameraComponent>();
	cam.FieldOfView = 62;
	// Not the first-person weapon, and not the players standing next to the robots.
	cam.RenderExcludeTags.Add( "viewmodel" );
	cam.RenderExcludeTags.Add( "player" );
	if ( old.IsValid() ) (cam.ZFar, cam.ZNear) = (old.ZFar, old.ZNear);
	oldCams = scene.GetAllComponents<CameraComponent>().Where( c => c.Enabled && c != cam ).ToArray();
	player.UseCameraControls = false;
	foreach ( var c in oldCams ) c.Enabled = false;
	camGo.Enabled = true;
}
void CamOff()
{
	if ( camGo == null ) return;
	camGo.Destroy();
	foreach ( var c in oldCams ) if ( c.IsValid() ) c.Enabled = true;
	player.UseCameraControls = oldControl;
	camGo = null;
}
void Look( Vector3 from, Vector3 at ) { CamOn(); cam.WorldPosition = from; cam.WorldRotation = Rotation.LookAt( at - from, Vector3.Up ); }
var shots = new System.Collections.Generic.List<string>();
async Task Shot( string name )
{
	await Task.Delay( 450, cancellationToken );
	var since = DateTime.UtcNow;
	Game.TakeScreenshot();
	await Task.Delay( 1300, cancellationToken );
	var file = System.IO.Directory.GetFiles( @"D:\_Games\Steam\steamapps\common\sbox\screenshots", "*.png" )
		.Where( f => System.IO.File.GetLastWriteTimeUtc( f ) >= since.AddSeconds( -.5 ) ).OrderByDescending( f => System.IO.File.GetLastWriteTimeUtc( f ) ).FirstOrDefault()
		?? throw new Exception( "No screenshot written for " + name );
	var dest = $@"{repo}\build\verification\kerfur\{name}.png";
	System.IO.File.Copy( file, dest, true );
	shots.Add( dest );
}
async Task Until( Func<bool> done, float seconds, string what )
{
	var timer = System.Diagnostics.Stopwatch.StartNew();
	while ( !done() ) { if ( timer.Elapsed.TotalSeconds > seconds ) throw new Exception( "Waited for " + what ); await Task.Delay( 40, cancellationToken ); }
}
void PutPlayer( Vector3 at, Vector3 lookAt )
{
	player.WorldPosition = Floor( at ) + Vector3.Up * 2;
	if ( player.GetComponent<Rigidbody>() is { } pb ) pb.Velocity = Vector3.Zero;
	player.EyeAngles = Rotation.LookAt( lookAt - (player.WorldPosition + Vector3.Up * 64), Vector3.Up ).Angles();
}
// Kerfur back in front of the socket, its rear (and plug) toward the wall, the player beside it so it stays put.
void Park()
{
	if ( !Networking.IsHost ) return;
	kerfur.WorldPosition = spot + Vector3.Up * 1;
	kerfur.WorldRotation = Rotation.LookAt( dir, Vector3.Up );
	kerfur.Transform.ClearInterpolation();
	if ( kerfur.GetComponent<Rigidbody>() is { } kb ) (kb.Velocity, kb.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
	PutPlayer( spot + right * 34 - dir * 14, spot + Vector3.Up * 12 );
}
object State()
{
	var cord = Cord();
	return new
	{
		Peer = who,
		Kerfur = kerfur.IsValid() ? new { Pos = V( kerfur.WorldPosition ), kerfur.IsOn, Battery = R( kerfur.Battery ), State = kerfur.State.ToString(), kerfur.MenuTitle } : null,
		Omega = omega.IsValid() ? V( omega.WorldPosition ) : null,
		Cord = cord.IsValid() ? new
		{
			Socket = cord.SocketName ?? "", cord.IsPluggedIn, cord.IsPowered, Plug = V( cord.WorldPosition ),
			PlugFromBody = R( cord.WorldPosition.Distance( cord.Anchor ) ), MaxLength = R( cord.MaxLength ), PullOut = R( cord.PullOut ),
			Owner = cord.Network.Owner?.DisplayName ?? "host", IsProxy = cord.IsProxy
		} : null,
		OmegaHasCord = omega.IsValid() && Votv.VotvPowerCord.ForAppliance( omega.GameObject ) != null,
		Shots = shots
	};
}

try
{
	switch ( step )
	{
		case "setup":
		{
			if ( !Networking.IsHost ) throw new Exception( "Run on the host" );
			var day = scene.GetAllComponents<Votv.VotvDayNight>().Single();
			(day.TimeOfDay, day.DayNightEnabled) = (.5f, false);
			var desk = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
			// scratchpad/kerfur.prefer names an outlet to try first (a hallway with room to drive, found by an earlier run).
			var preferFile = repo + @"\scratchpad\kerfur.prefer";
			var prefer = System.IO.File.Exists( preferFile ) ? System.IO.File.ReadAllText( preferFile ).Trim() : "";
			foreach ( var s in scene.GetAllComponents<Votv.VotvPowerSocket>().Where( s => s.HasPower && !s.Occupied ).OrderBy( s => s.GameObject.Name == prefer ? -1 : s.WorldPosition.Distance( desk.WorldPosition ) ) )
			{
				// The plug seats along the outlet's +X, so that is the side of the wall it is on.
				var d = s.SocketForward.WithZ( 0 ).Normal;
				var from = s.SocketPosition + d * 16 + Vector3.Up * 16;
				var run = scene.Trace.Ray( from, from + d * 360 ).Radius( 12 ).WithoutTags( "player", "votv-npc" ).Run();
				if ( run.Hit && run.Distance < 180 ) continue;
				var floor = scene.Trace.Ray( s.SocketPosition + d * 64 + Vector3.Up * 10, s.SocketPosition + d * 64 + Vector3.Down * 60 ).WithoutTags( "player", "votv-npc" ).Run();
				var drop = s.SocketPosition.z - floor.EndPosition.z;
				if ( !floor.Hit || drop < 3 || drop > 40 ) continue;
				(socket, dir, spot) = (s, d, floor.EndPosition);
				break;
			}
			if ( socket == null ) throw new Exception( "No powered socket with clear floor" );
			Sides();
			System.IO.File.WriteAllText( socketFile, $"{socket.GameObject.Name}|{dir.x}|{dir.y}" );
			var yaw = Rotation.LookAt( dir, Vector3.Up ).Yaw();
			if ( !kerfur.IsValid() )
				kerfur = ((GameObject)typeof( Votv.VotvKerfur ).GetMethod( "HostSpawn", all ).Invoke( null, new object[] { scene, spot + Vector3.Up, yaw, 0 } )).GetComponent<Votv.VotvKerfur>();
			// An Omega left by an earlier run would stand in the way; the "omega" step brings one back at the end.
			if ( omega.IsValid() ) { omega.GameObject.Destroy(); omega = null; }
			Park();
			await Task.Delay( 1500, cancellationToken );
			return new { Socket = socket.GameObject.Name, SocketAt = V( socket.SocketPosition ), Dir = V( dir * 100 ), Spot = V( spot ), socket.HasPower, State = State() };
		}
		case "rig":
		{
			// Each robot alone on open ground 200 in out from the wall, the player just ahead of it (not drawn), six views.
			var open = Floor( spot + dir * 200 );
			var info = new System.Collections.Generic.List<object>();
			async Task Views( string name, GameObject go, float height, float dist )
			{
				var centre = go.WorldPosition + Vector3.Up * height;
				var f = go.WorldRotation.Forward;
				var r = go.WorldRotation.Right;
				Look( centre + f * dist + Vector3.Up * 8, centre ); await Shot( $"rig-{name}-front" );
				Look( centre + (f + r).Normal * dist + Vector3.Up * 14, centre ); await Shot( $"rig-{name}-quarter" );
				Look( centre + r * dist + Vector3.Up * 8, centre ); await Shot( $"rig-{name}-side" );
				Look( centre - f * dist + Vector3.Up * 8, centre ); await Shot( $"rig-{name}-back" );
			}
			omega.RequestCommand( "idle" );
			omega.WorldPosition = Floor( spot + dir * 60 - right * 60 ) + Vector3.Up;
			kerfur.WorldPosition = open + Vector3.Up;
			kerfur.WorldRotation = Rotation.LookAt( dir, Vector3.Up );
			PutPlayer( open + dir * 36, open );
			await Task.Delay( 2500, cancellationToken );
			var cord = Cord();
			var face = kerfur.GameObject.Children.FirstOrDefault( c => c.Name.Contains( "ace" ) );
			info.Add( new { Kerfur = "forward dot", Plug = R( Vector3.Dot( cord.WorldPosition - kerfur.WorldPosition, kerfur.WorldRotation.Forward ) ),
				ToPlayer = R( Vector3.Dot( player.WorldPosition - kerfur.WorldPosition, kerfur.WorldRotation.Forward ) ),
				Children = kerfur.GameObject.Children.Select( c => $"{c.Name} @ {V( c.LocalPosition )} yaw {c.LocalRotation.Yaw():0}" ).ToArray() } );
			await Views( "kerfur", kerfur.GameObject, 24, 80 );
			// The service arms out (kerfus_Anim played forward, as while fixing a server).
			var arms = kerfur.GameObject.Children.Select( c => c.GetComponent<Votv.VotvAnimator>() ).First( a => a.IsValid() );
			(arms.Loop, arms.PlaybackRate) = (false, 1f);
			await Task.Delay( 1800, cancellationToken );
			var kc = kerfur.WorldPosition + Vector3.Up * 24;
			Look( kc + (kerfur.WorldRotation.Forward + kerfur.WorldRotation.Right).Normal * 90 + Vector3.Up * 14, kc ); await Shot( "rig-kerfur-arms" );
			arms.PlaybackRate = -1.5f;

			kerfur.WorldPosition = Floor( spot + dir * 60 - right * 60 ) + Vector3.Up;
			omega.WorldPosition = open + Vector3.Up;
			omega.WorldRotation = Rotation.LookAt( dir, Vector3.Up );
			PutPlayer( open + dir * 40, open );
			await Task.Delay( 2000, cancellationToken );
			info.Add( new { Omega = "children", Children = omega.GameObject.Children.Select( c => $"{c.Name} @ {V( c.LocalPosition )} yaw {c.LocalRotation.Yaw():0}" ).ToArray() } );
			await Views( "omega", omega.GameObject, 40, 110 );
			// Mid-stride: it follows the player, who steps well away.
			omega.RequestCommand( "follow" );
			PutPlayer( open + dir * 150 + right * 150, omega.WorldPosition );
			await Task.Delay( 1300, cancellationToken );
			var oc = omega.WorldPosition + Vector3.Up * 40;
			Look( oc + omega.WorldRotation.Right * 110 + Vector3.Up * 8, oc ); await Shot( "rig-omega-walk" );
			omega.RequestCommand( "idle" );
			omega.WorldPosition = Floor( spot + dir * 150 - right * 80 ) + Vector3.Up;
			Park();
			var bones = new System.Collections.Generic.List<object>();
			foreach ( var a in scene.GetAllComponents<Votv.VotvAnimator>() )
				bones.Add( new { a.GameObject.Parent.Name, a.MeshPath, a.AnimPath, a.Time, a.PlaybackRate, a.Loop } );
			return new { Info = info, Animators = bones, State = State() };
		}
		case "rest":
		{
			Park();
			await Task.Delay( 1200, cancellationToken );
			var cord = Cord();
			if ( !cord.IsReeledIn || cord.WorldPosition.Distance( cord.Anchor ) > 3 ) throw new Exception( $"Plug is {cord.WorldPosition.Distance( cord.Anchor )} in from the body at rest" );
			Look( cord.Anchor - dir * 34 + right * 30 + Vector3.Up * 14, cord.Anchor + Vector3.Up * 6 ); await Shot( "cable-1-rest" );
			// It rides along: move the robot and look again.
			kerfur.WorldPosition += dir * 30 + right * 12;
			await Task.Delay( 600, cancellationToken );
			var after = cord.WorldPosition.Distance( cord.Anchor );
			Park();
			return new { RestDistanceAfterMove = R( after ), State = State() };
		}
		case "aim":
		{
			Park();
			await Task.Delay( 900, cancellationToken );
			var cord = Cord();
			string aimed = null;
			float distance = 0;
			// Sandbox starts in its own mode (physgun); the VotV hands are the P key.
			var sys = scene.GetAllComponents<Votv.VotvPlayerSystem>().First( x => !x.IsProxy );
			var votvMode = sys.IsVotvMode;
			// Within 100 cm of the robot, so it waits instead of driving up to the player.
			foreach ( var stand in new[] { -dir * 16 + right * 22, -dir * 16 - right * 22, right * 30, -right * 30, -dir * 26 } )
			{
				PutPlayer( cord.WorldPosition + stand, cord.WorldPosition );
				await Task.Delay( 600, cancellationToken );
				player.EyeAngles = Rotation.LookAt( cord.WorldPosition - player.EyePosition, Vector3.Up ).Angles();
				await Task.Delay( 150, cancellationToken );
				var hit = scene.Trace.Ray( player.EyePosition, player.EyePosition + player.EyeAngles.Forward * 120 ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
				(aimed, distance) = (hit.GameObject?.Name, hit.Distance);
				if ( hit.GameObject == cord.GameObject ) break;
			}
			return new { AimedAt = aimed, Distance = R( distance ), VotvMode = votvMode, State = State() };
		}
		case "omega":
		{
			// Kerfur-Omega beside the wheeled Kerfur: it gets no cord.
			if ( !omega.IsValid() )
				omega = ((GameObject)typeof( Votv.VotvKerfurOmega ).GetMethod( "HostSpawn", all ).Invoke( null, new object[] { scene, Floor( kerfur.WorldPosition + dir * 40 ) + Vector3.Up, 0f, 0 } )).GetComponent<Votv.VotvKerfurOmega>();
			omega.RequestCommand( "idle" );
			await Task.Delay( 1500, cancellationToken );
			var between = (kerfur.WorldPosition + omega.WorldPosition) / 2 + Vector3.Up * 36;
			Look( between + right * 110 + Vector3.Up * 10, between ); await Shot( "both-robots" );
			return new { Cords = scene.GetAllComponents<Votv.VotvPowerCord>().Count( c => c.Appliance == omega.GameObject ), State = State() };
		}
		case "face":
		{
			// The wheeled Kerfur's face screen against its head, from three sides.
			var c = kerfur.WorldPosition + Vector3.Up * 40;
			var f = kerfur.WorldRotation.Forward;
			var r = kerfur.WorldRotation.Right;
			Look( c + f * 45 + Vector3.Up * 4, c ); await Shot( "face-kerfur-front" );
			Look( c + (f + r).Normal * 45 + Vector3.Up * 6, c ); await Shot( "face-kerfur-quarter" );
			Look( c + r * 45 + Vector3.Up * 2, c ); await Shot( "face-kerfur-side" );
			return State();
		}
		case "held":
		{
			var system = scene.GetAllComponents<Votv.VotvPlayerSystem>().First( s => !s.IsProxy );
			var interact = system.GetType().GetProperty( "Interact", all ).GetValue( system );
			var grabbing = (bool)interact.GetType().GetProperty( "Grabbing", all ).GetValue( interact );
			var cord = Cord();
			if ( !grabbing || cord.IsReeledIn ) throw new Exception( $"Not carrying the plug (grabbing {grabbing}, reeled in {cord.IsReeledIn})" );
			// Walk backwards along the wall, paying out cable.
			var start = player.WorldPosition;
			for ( var i = 1; i <= 16; i++ ) { player.WorldPosition = start + dir * (5.5f * i); await Task.Delay( 90, cancellationToken ); }
			await Task.Delay( 700, cancellationToken );
			var mid = (cord.Anchor + cord.WorldPosition) / 2;
			Look( mid + dir * 70 + right * 55 + Vector3.Up * 30, mid ); await Shot( "cable-2-stretched" );
			CamOff();
			return new { Grabbing = grabbing, State = State() };
		}
		case "tosocket":
		{
			// Still carrying: walk up to the outlet and look at it. The real E key press comes next (VotV's release-to-connect).
			var cord = Cord();
			PutPlayer( socket.SocketPosition + dir * 34, socket.SocketPosition );
			// Holds the crosshair on the outlet for 3.5 s (or until it is in), as a player would while pressing E.
			for ( var i = 0; i < 175 && !cord.IsPluggedIn; i++ )
			{
				player.EyeAngles = Rotation.LookAt( socket.SocketPosition - player.EyePosition, Vector3.Up ).Angles();
				await Task.Delay( 20, cancellationToken );
			}
			return new { PlugFromOutlet = R( cord.WorldPosition.Distance( socket.SocketPosition ) ), Reeled = cord.IsReeledIn, State = State() };
		}
		case "plug":
		{
			var cord = Cord();
			await Until( () => cord.IsPluggedIn, 4, "the plug to go in" );
			var before = kerfur.Battery;
			PutPlayer( spot + right * 34 + dir * 20, spot );
			await Task.Delay( 2500, cancellationToken );
			var mid = (cord.Anchor + cord.WorldPosition) / 2;
			Look( mid + dir * 60 + right * 62 + Vector3.Up * 26, mid ); await Shot( "cable-3-plugged" );
			return new { BatteryBefore = before, BatteryAfter = kerfur.Battery, State = State() };
		}
		case "tether":
		{
			var cord = Cord();
			if ( !cord.IsPluggedIn ) throw new Exception( "Not plugged in" );
			// The player waits 165 in out: Kerfur follows to 100 cm of them, which leaves it at about the cable's length.
			PutPlayer( socket.SocketPosition + dir * 165, socket.SocketPosition );
			await Task.Delay( 6000, cancellationToken );
			// If furniture kept it from driving out by itself, it is stood at the cable's length instead.
			var placed = cord.Anchor.Distance( socket.SocketPosition ) < cord.MaxLength - 12;
			if ( placed )
			{
				kerfur.WorldPosition = Floor( socket.SocketPosition + dir * 124 ) + Vector3.Up;
				kerfur.WorldRotation = Rotation.LookAt( dir, Vector3.Up );
				kerfur.Transform.ClearInterpolation();
				await Task.Delay( 1200, cancellationToken );
			}
			var mid = (cord.Anchor + cord.WorldPosition) / 2;
			Look( mid + right * 75 + dir * 40 + Vector3.Up * 34, mid ); await Shot( "cable-4-tethered" );
			return new { BodyFromSocket = R( cord.Anchor.Distance( socket.SocketPosition ) ), PlacedByProbe = placed, State = State() };
		}
		case "soft":
		{
			// Switched off and shoved straight out: the soft limit must slow it and pull it back before the pull-out distance.
			var cord = Cord();
			if ( !cord.IsPluggedIn ) throw new Exception( "Not plugged in" );
			if ( kerfur.IsOn ) { kerfur.RequestCommand( "toggle" ); await Task.Delay( 400, cancellationToken ); }
			PutPlayer( socket.SocketPosition + dir * 30, kerfur.WorldPosition );
			var body = kerfur.GetComponent<Rigidbody>();
			kerfur.WorldPosition = Floor( socket.SocketPosition + dir * 100 ) + Vector3.Up;
			kerfur.WorldRotation = Rotation.LookAt( dir, Vector3.Up );
			kerfur.Transform.ClearInterpolation();
			await Task.Delay( 250, cancellationToken );
			body.Sleeping = false;
			(body.Velocity, body.AngularVelocity) = (dir * 140, Vector3.Zero);
			float farthest = 0;
			var samples = new System.Collections.Generic.List<float>();
			for ( var i = 0; i < 60; i++ )
			{
				var d = cord.Anchor.Distance( socket.SocketPosition );
				farthest = MathF.Max( farthest, d );
				if ( i % 6 == 0 ) samples.Add( R( d ) );
				await Task.Delay( 50, cancellationToken );
			}
			var stillIn = cord.IsPluggedIn;
			if ( !kerfur.IsOn ) kerfur.RequestCommand( "toggle" );
			return new { Farthest = R( farthest ), Samples = samples, StillPluggedIn = stillIn, State = State() };
		}
		case "pullout":
		{
			var cord = Cord();
			if ( !cord.IsPluggedIn ) throw new Exception( "Not plugged in" );
			if ( !kerfur.IsOn ) { kerfur.RequestCommand( "toggle" ); await Task.Delay( 400, cancellationToken ); }
			PutPlayer( socket.SocketPosition + dir * 330, socket.SocketPosition );
			float last = 0;
			var pushed = false;
			var timer = System.Diagnostics.Stopwatch.StartNew();
			while ( cord.IsPluggedIn )
			{
				last = cord.Anchor.Distance( socket.SocketPosition );
				// It follows by itself; if the room's clutter stalls it for 12 s, the probe rolls it along at its own cruise speed.
				if ( timer.Elapsed.TotalSeconds > 12 )
				{
					pushed = true;
					var kb = kerfur.GetComponent<Rigidbody>();
					kb.Velocity = (dir * 59).WithZ( kb.Velocity.z );
				}
				if ( timer.Elapsed.TotalSeconds > 30 ) throw new Exception( $"Waited for the plug to pull out; body is {last} in from the outlet" );
				await Task.Delay( 20, cancellationToken );
			}
			await Task.Delay( 900, cancellationToken );
			var rest = cord.WorldPosition.Distance( cord.Anchor );
			var c = kerfur.WorldPosition + Vector3.Up * 20;
			Look( c - dir * 62 + right * 55 + Vector3.Up * 22, c ); await Shot( "cable-5-pulled-out" );
			return new { BodyFromSocketAtPullOut = R( last ), PushedByProbe = pushed, PlugFromBodyAfter = R( rest ), ReeledIn = cord.IsReeledIn, State = State() };
		}
		case "read":
			return State();
		case "clientshot":
		{
			var cord = Cord();
			PutPlayer( socket.SocketPosition + dir * 75 + right * 70, (cord.Anchor + cord.WorldPosition) / 2 );
			await Task.Delay( 1200, cancellationToken );
			player.EyeAngles = Rotation.LookAt( (cord.Anchor + cord.WorldPosition) / 2 - player.EyePosition, Vector3.Up ).Angles();
			await Shot( $"cable-{who}-view-{(cord.IsPluggedIn ? "plugged" : "unplugged")}" );
			return State();
		}
		case "clientcarry":
		{
			// The client takes the plug the way VotvInteract.Grab does and carries it to the outlet; the host must plug it.
			var cord = Cord();
			if ( cord.IsPluggedIn ) throw new Exception( "Already plugged in" );
			PutPlayer( socket.SocketPosition + dir * 60 + right * 30, socket.SocketPosition );
			await Task.Delay( 800, cancellationToken );
			var body = cord.GetComponent<Rigidbody>();
			var interactType = typeof( Votv.VotvPlayerSystem ).Assembly.GetType( "Votv.VotvInteract" );
			if ( !(bool)interactType.GetMethod( "Own", all ).Invoke( null, new object[] { body } ) ) throw new Exception( "Could not take the plug" );
			Call( cord, "BeginHold" );
			var from = cord.WorldPosition;
			var done = false;
			for ( var i = 0; i <= 40 && !done; i++ )
			{
				body.WorldPosition = Vector3.Lerp( from, socket.SocketPosition, i / 40f );
				body.Velocity = Vector3.Zero;
				done = (bool)Call( cord, "WhileHeld" );
				await Task.Delay( 50, cancellationToken );
			}
			await Until( () => cord.IsPluggedIn, 5, "the host to plug it in" );
			await Task.Delay( 600, cancellationToken );
			return State();
		}
		case "clientunplug":
		{
			var cord = Cord();
			if ( !cord.IsPluggedIn ) throw new Exception( "Not plugged in" );
			PutPlayer( socket.SocketPosition + dir * 60 + right * 30, socket.SocketPosition );
			await Task.Delay( 600, cancellationToken );
			cord.RequestUnplug();
			await Until( () => !cord.IsPluggedIn, 5, "the host to unplug it" );
			await Task.Delay( 900, cancellationToken );
			return State();
		}
		default: throw new Exception( "Unknown step " + step );
	}
}
finally { CamOff(); }
