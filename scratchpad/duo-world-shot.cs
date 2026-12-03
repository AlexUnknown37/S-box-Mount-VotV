var scene=Game.ActiveScene;
var player=scene.GetAllComponents<PlayerController>().First(p=>!p.IsProxy);
var atv=scene.GetAllComponents<Votv.VotvAtv>().First();
player.WorldPosition=atv.WorldPosition+Vector3.Up*35-Vector3.Forward*180;
player.EyeAngles=new Angles(11,0,0);
await Task.Delay(1200,cancellationToken);
Game.TakeScreenshot();
return "Captured client overworld";
