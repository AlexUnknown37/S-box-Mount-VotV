// Client: network-own the vended soda, as a physgun grab or a carry would, right before this client leaves.
var scene = Game.ActiveScene;
if (Networking.IsHost) throw new Exception("Run this on the client");
// The map prop the host just pocketed must be hidden here too.
// A small food prop from the map itself: always pocketable, and the pick doesn't depend on whether it is hidden yet.
var pocket = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true, Kind: Votv.VotvItemKind.Food }).OrderBy(g => g.Id).First();
if (pocket.Active) throw new Exception("The host's pickup of a map prop did not hide it on the client");
var soda = scene.GetAllComponents<Votv.VotvPropMeta>().First(p => p.PropId == "sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement")).GameObject;
soda.Network.TakeOwnership();
await Task.Delay(700, cancellationToken);
if (soda.IsProxy) throw new Exception("Client did not take the soda's ownership");
return new { soda.Id, Mine = true, Orphan = soda.Network.NetworkOrphaned.ToString() };
