// Steam lobbies this process is in. Sandbox opens a public one on startup: make each private and say what was found.
// Engine 26.12.01 moved the type to Sandbox.SteamApi.Lobby(ulong); older builds had Steamworks.Data.Lobby(SteamId).
var asm = typeof(Sandbox.Networking).Assembly;
var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
var active = (asm.GetType("Sandbox.LobbyManager")?.GetProperty("ActiveLobbies", flags)?.GetValue(null) as System.Collections.Generic.IEnumerable<ulong>)?.ToList() ?? new();
var lobbyType = asm.GetType("Sandbox.SteamApi.Lobby") ?? throw new Exception("No lobby type in this engine build: lobbies cannot be hidden. Stop and fix scratchpad/lobbies.cs.");
var hidden = 0;
var data = new System.Collections.Generic.List<string>();
foreach (var id in active)
{
	var lobby = Activator.CreateInstance(lobbyType, flags, null, new object[] { id }, null);
	if (lobbyType.GetMethod("SetPrivate", flags).Invoke(lobby, null) is true) hidden++;
	lobbyType.GetMethod("SetData", flags).Invoke(lobby, new object[] { "hidden", "1" });
	data.Add($"{id}: members {lobbyType.GetProperty("MemberCount", flags).GetValue(lobby)}");
}
if (hidden != active.Count) throw new Exception($"Only {hidden} of {active.Count} lobbies went private");
return new { SteamLobbies = active.Count, MadePrivate = hidden, Lobbies = data, Connections = Networking.Connections.Count };
