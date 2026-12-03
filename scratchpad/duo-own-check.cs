// Host, after the owning client left: the soda must still exist and be the host's to simulate.
var scene = Game.ActiveScene;
if (Networking.Connections.Count != 1) throw new Exception("The client is still connected");
var sodas = scene.GetAllComponents<Votv.VotvPropMeta>().Where(p => p.PropId == "sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement")).ToArray();
if (sodas.Length != 1 || sodas[0].GameObject.IsProxy) throw new Exception($"The client's prop did not survive its owner leaving: {sodas.Length} left");
return new { SurvivedOwnerLeaving = true, sodas[0].GameObject.Id, HostSimulates = !sodas[0].GameObject.IsProxy };
