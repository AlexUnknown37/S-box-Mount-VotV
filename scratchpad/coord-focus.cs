// Stands the local player at the Coordinates station and focuses its screen (left focused for real key presses).
var scene = Game.ActiveScene;
var c = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
var floor = scene.Trace.Ray( c.WorldPosition + Vector3.Up * 10, c.WorldPosition + Vector3.Down * 130 ).WithoutTags( "player" ).Run();
player.WorldPosition = c.WorldPosition.WithZ( floor.Hit ? floor.EndPosition.z + 3 : c.WorldPosition.z - 25 ) - c.WorldRotation.Forward * 30;
await Task.Delay( 700, cancellationToken );
player.EyeAngles = Rotation.LookAt( c.WorldPosition - player.EyePosition, Vector3.Up ).Angles();
if ( !c.Press( new() { Source = player, Ray = player.EyeTransform.ForwardRay } ) ) throw new Exception( "Cannot focus Coordinates" );
return "focused";
