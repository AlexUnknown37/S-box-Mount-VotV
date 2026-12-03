var spawn = typeof(Votv.VotvPlayerSystem).Assembly.GetType("Votv.VotvInventory").GetMethod("Spawn");
GameObject Spawn(Votv.VotvItem item, Vector3 position) =>
	(GameObject)spawn.Invoke(null, new object[]{item,position,Rotation.Identity,Vector3.Zero,Guid.Empty,null});
var scene = Game.ActiveScene;
var vend = scene.GetAllComponents<Votv.VotvVending>().First(x => x.Kind == "soda");
var player = scene.GetAllComponents<PlayerController>().First(p => !p.IsProxy);
var chair = player.GetComponentInParent<BaseChair>();
if (chair.IsValid()) chair.AskToLeave(player);
player.StopPressing();
await Task.Delay(450, cancellationToken);
// Stand where the machine drops its cans, and put the fixtures at foot level so a peer standing at one stays in reach.
player.WorldPosition = vend.WorldPosition + vend.WorldRotation.Forward * 45 + Vector3.Up * 20;
for (var i = 0; i < 20 && !player.GroundObject.IsValid(); i++) await Task.Delay(150, cancellationToken);
if (!player.GroundObject.IsValid()) throw new Exception($"Host player never landed in front of the vending machine ({player.WorldPosition})");
var feet = player.WorldPosition;
var names = new[] { ("Duo race target", Votv.VotvItemKind.Generic), ("Duo remote target", Votv.VotvItemKind.Generic), ("Duo stash", Votv.VotvItemKind.Container) };
for (var i = 0; i < names.Length; i++)
{
	var prop = Spawn(new Votv.VotvItem { DisplayName = names[i].Item1, Kind = names[i].Item2 }, feet + Vector3.Up * 12 + vend.WorldRotation.Right * (i * 14 - 14));
	prop.GetComponent<Rigidbody>().MotionEnabled = false;
}
return new { Spawned = names.Length, Feet = feet };
