var scene = Game.ActiveScene;
if (Networking.IsHost) throw new Exception("Run this on the client");
var player = scene.GetAllComponents<PlayerController>().First(p => !p.IsProxy);
var vend = scene.GetAllComponents<Votv.VotvVending>().First(x => x.Kind == "soda");
var recv = scene.GetAllComponents<Votv.VotvReceiver>().First();
var desk = recv.GetType().GetProperty("Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
int Points() { var d = desk.GetValue(recv); return (int)d.GetType().GetProperty("Credits").GetValue(d); }
int Sodas() => scene.GetAllComponents<Votv.VotvPropMeta>().Count(p => p.PropId == "sn_soda_0" && p.WorldPosition.Distance(vend.WorldPosition) < 200);
player.WorldPosition = vend.WorldPosition + Vector3.Up * 48;
await Task.Delay(750, cancellationToken);
var (pointsBefore, sodasBefore) = (Points(), Sodas());
vend.RequestVend("sn_soda_0");
for (var i = 0; i < 20 && (Points() == pointsBefore || Sodas() == sodasBefore); i++) await Task.Delay(250, cancellationToken);
if (Points() != pointsBefore - 6 || Sodas() != sodasBefore + 1)
	throw new Exception($"Client vend did not reach this peer: points {pointsBefore} -> {Points()}, sodas {sodasBefore} -> {Sodas()}");
var terminal = scene.GetAllComponents<Votv.VotvComputer>().First(c => c.Station == "Terminal" && c.Title.Contains("ROOT"));
player.WorldPosition = terminal.WorldPosition + Vector3.Up * 35;
await Task.Delay(750, cancellationToken);
terminal.SendCommand("sv.ping");
for (var i = 0; i < 20 && terminal.Readout?.Contains("sv.ping") != true; i++) await Task.Delay(250, cancellationToken);
if (terminal.Readout?.Contains("sv.ping") != true) throw new Exception("Terminal command did not come back from the host");
return new { VendPoints = new[] { pointsBefore, Points() }, Sodas = new[] { sodasBefore, Sodas() }, TerminalEchoed = true };
