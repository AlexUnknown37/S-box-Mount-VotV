var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
var game = typeof(Sandbox.Application).GetProperty("IsJoinLocal", flags);
var networking = typeof(Sandbox.Networking);
var net = networking.GetField("System", flags).GetValue(null);
if (net == null || !Networking.IsHost) throw new InvalidOperationException("Sandbox is not hosting");
var was = game.GetValue(null);
try
{
	game.SetValue(null, true);
	networking.GetMethod("AddLocalListenSocket", flags).Invoke(null, new[] { net });
}
finally
{
	game.SetValue(null, was);
}
return "Loopback listener ready";
