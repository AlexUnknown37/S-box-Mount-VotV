var scene = Game.ActiveScene;
var player = scene.GetAllComponents<PlayerController>().First(p => !p.IsProxy);
var atv = scene.GetAllComponents<Votv.VotvAtv>().First();
var chair = atv.GameObject.Components.GetAll<BaseChair>().First();
player.WorldPosition = atv.WorldPosition + Vector3.Up * 42;
await Task.Delay(800, cancellationToken);
var pressed = ((Component.IPressable)chair).Press(new() {Source = player, Ray = player.EyeTransform.ForwardRay});
await Task.Delay(850, cancellationToken);
var start = atv.WorldPosition;
atv.RequestToggle(0);
for (var i = 0; i < 25; i++)
{
	atv.RequestControls(1);
	await Task.Delay(100, cancellationToken);
}
atv.RequestControls(0);
if (atv.WorldPosition.Distance(start) < 60 || atv.Fuel >= 100 || !atv.IsProxy) throw new Exception("Host driving did not advance the ATV");
return new { atv.GameObject.Id, Pressed = pressed, Seat = chair.GetOccupant()?.GameObject.Id, atv.Brake, atv.Driving, atv.Fuel, Start = start, End = atv.WorldPosition };
