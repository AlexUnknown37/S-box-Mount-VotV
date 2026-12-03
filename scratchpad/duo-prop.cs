// Client: take the vended soda, carry it to open ground beside the ATV, let this peer's physics rest it there.
var scene = Game.ActiveScene;
if (Networking.IsHost) throw new Exception("Run this on the client");
var player = scene.GetAllComponents<PlayerController>().First(p => !p.IsProxy);
var prop = scene.GetAllComponents<Votv.VotvPropMeta>().Where(p => p.PropId == "sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement"))
	.OrderBy(p => p.WorldPosition.Distance(player.WorldPosition)).FirstOrDefault() ?? throw new Exception("The vended soda did not replicate to the client");
var go = prop.GameObject;
var chair = player.GetComponentInParent<BaseChair>();
if (chair.IsValid()) chair.AskToLeave(player);
player.StopPressing();
await Task.Delay(450, cancellationToken);
var atv = scene.GetAllComponents<Votv.VotvAtv>().First();
var was = go.WorldPosition;
var target = atv.WorldPosition + atv.WorldRotation.Right * 80 + Vector3.Up * 40;
player.WorldPosition = target + atv.WorldRotation.Right * 50;
var owned = go.Network.TakeOwnership();
await Task.Delay(500, cancellationToken);
if (go.IsProxy) throw new Exception("Client did not take the prop's ownership");
go.WorldPosition = target;
go.Transform.ClearInterpolation();
var body = go.GetComponent<Rigidbody>();
body.Velocity = Vector3.Zero;
body.Sleeping = false;
for (var i = 0; i < 40 && (i < 6 || body.Velocity.Length > 30); i++) await Task.Delay(250, cancellationToken);
var now = go.WorldPosition;
// It must come to rest on this peer's copy of the ground, not fall through it.
if (now.Distance(was) < 15 || target.z - now.z > 90 || body.Velocity.Length > 30)
	throw new Exception($"Client-simulated prop did not rest on the ground: target {target}, now {now}, velocity {body.Velocity.Length:0}");
// The same for one of the map's own loose props (built by each machine, matched by id).
var mapProps = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.Network.OwnerTransfer == OwnerTransfer.Takeover && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true }).OrderBy(g => g.Id).Take(2).ToArray();
var map = mapProps[0];
var mapWas = map.WorldPosition;
var mapTarget = atv.WorldPosition + atv.WorldRotation.Left * 80 + Vector3.Up * 40;
map.Network.TakeOwnership();
await Task.Delay(500, cancellationToken);
if (map.IsProxy) throw new Exception("Client did not take the map prop's ownership");
map.WorldPosition = mapTarget;
map.Transform.ClearInterpolation();
var mapBody = map.GetComponent<Rigidbody>();
mapBody.Velocity = Vector3.Zero;
mapBody.Sleeping = false;
for (var i = 0; i < 40 && (i < 6 || mapBody.Velocity.Length > 30); i++) await Task.Delay(250, cancellationToken);
if (map.WorldPosition.Distance(mapTarget) > 120 || mapBody.Velocity.Length > 30)
	throw new Exception($"Client-simulated map prop did not rest on the ground: target {mapTarget}, now {map.WorldPosition}");
return new { go.Id, Owned = owned, Proxy = go.IsProxy, Was = was, Now = now, MapProp = map.Name, MapWas = mapWas, MapNow = map.WorldPosition };
