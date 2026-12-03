// Host: pocket one of the map's own loose props, so the peers and a late joiner must see it gone.
var scene = Game.ActiveScene;
if (!Networking.IsHost) throw new Exception("Run this on the host");
// A small food prop from the map itself: always pocketable, and the pick doesn't depend on whether it is hidden yet.
var pocket = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true, Kind: Votv.VotvItemKind.Food }).OrderBy(g => g.Id).First();
var prop = pocket;
var player = scene.GetAllComponents<PlayerController>().First(p => !p.IsProxy);
player.WorldPosition = prop.WorldPosition + Vector3.Up * 10;
await Task.Delay(300, cancellationToken);
Votv.VotvWorldSync.Find(scene).RequestCollect(prop.Id, 0);
for (var i = 0; i < 20 && prop.Active; i++) await Task.Delay(150, cancellationToken);
if (prop.Active) throw new Exception($"Host could not pocket the map prop {prop.Name}");
return new { prop.Id, prop.Name, Hidden = !prop.Active };
