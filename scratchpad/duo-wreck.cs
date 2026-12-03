// Client, while duo-save.cs runs on the host: once the host has saved and started wrecking the world (ATV fuel drops
// to 9), carry the soda this client owns somewhere else, so Load has to take it back from a remote owner.
var scene = Game.ActiveScene;
if (Networking.IsHost) throw new Exception("Run this on the client");
var atv = scene.GetAllComponents<Votv.VotvAtv>().First();
var soda = scene.GetAllComponents<Votv.VotvPropMeta>().First(p => p.PropId == "sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement")).GameObject;
for (var i = 0; i < 240 && MathF.Abs(atv.Fuel - 9) > .5f; i++) await Task.Delay(250, cancellationToken);
if (MathF.Abs(atv.Fuel - 9) > .5f) throw new Exception($"The host never got past its save (ATV fuel {atv.Fuel})");
if (soda.IsProxy) throw new Exception("The client no longer owns the soda");
var was = soda.WorldPosition;
soda.WorldPosition = was + atv.WorldRotation.Right * 140 + Vector3.Up * 30;
soda.Transform.ClearInterpolation();
soda.GetComponent<Rigidbody>().Sleeping = false;
// The host's Load takes it back within a moment; duo-save.cs checks that it saw the move first.
return new { CarriedFrom = was, CarriedTo = soda.WorldPosition };
