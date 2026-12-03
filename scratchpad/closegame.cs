// Leave every Steam lobby and disconnect before sbox exits, so no ghost lobby stays in the public server browser.
// Engine 26.12.01 moved the type to Sandbox.SteamApi.Lobby(ulong); the old Steamworks.Data.Lobby lookup silently did nothing.
var asm = typeof(Sandbox.Networking).Assembly;
var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
var property = asm.GetType("Sandbox.LobbyManager")?.GetProperty("ActiveLobbies", flags) ?? throw new Exception("No LobbyManager.ActiveLobbies in this engine build: fix scratchpad/closegame.cs before quitting.");
System.Collections.Generic.List<ulong> Active() => (property.GetValue(null) as System.Collections.Generic.IEnumerable<ulong>)?.ToList() ?? new();
var lobbyType = asm.GetType("Sandbox.SteamApi.Lobby") ?? throw new Exception("No lobby type in this engine build: fix scratchpad/closegame.cs before quitting.");
var found = Active();
Sandbox.Networking.Disconnect();
await Task.Delay(500, cancellationToken);
// Whatever the disconnect left behind.
foreach (var id in Active())
	lobbyType.GetMethod("Leave", flags).Invoke(Activator.CreateInstance(lobbyType, flags, null, new object[] { id }, null), null);
await Task.Delay(500, cancellationToken);
return $"disconnected, lobbies before={found.Count}, after={Active().Count}";
