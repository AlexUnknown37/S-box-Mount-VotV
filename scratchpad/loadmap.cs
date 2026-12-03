// Immediately privatize Sandbox's lobby so it never appears in the public server list,
// then point MapInstance at the VotV overworld and wait for its objects to appear.
var asm = typeof(Sandbox.Networking).Assembly;
var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
var activeProp = asm.GetType( "Sandbox.LobbyManager" )?.GetProperty( "ActiveLobbies", flags ) ?? throw new Exception( "No LobbyManager.ActiveLobbies in this engine build: the lobby cannot be hidden." );
// Engine 26.12.01 moved the type to Sandbox.SteamApi.Lobby(ulong); the old Steamworks.Data.Lobby lookup silently did nothing.
var lobbyType = asm.GetType( "Sandbox.SteamApi.Lobby" ) ?? throw new Exception( "No lobby type in this engine build: the lobby cannot be hidden." );
var done = new System.Collections.Generic.HashSet<ulong>();

int PrivatizeLobbies()
{
	foreach ( var id in (activeProp.GetValue( null ) as System.Collections.Generic.IEnumerable<ulong>)?.ToList() ?? new() )
	{
		var lobby = Activator.CreateInstance( lobbyType, flags, null, new object[] { id }, null );
		if ( lobbyType.GetMethod( "SetPrivate", flags ).Invoke( lobby, null ) is true ) done.Add( id );
		lobbyType.GetMethod( "SetData", flags ).Invoke( lobby, new object[] { "hidden", "1" } );
	}
	return done.Count;
}

var sw = System.Diagnostics.Stopwatch.StartNew();
MapInstance map = null;
int privatized = 0;
while ( sw.Elapsed.TotalSeconds < 60 )
{
	cancellationToken.ThrowIfCancellationRequested();
	privatized = Math.Max( privatized, PrivatizeLobbies() );
	map = Game.ActiveScene?.GetAllComponents<MapInstance>().FirstOrDefault();
	if ( map is not null ) break;
	await Task.Delay( 500 );
}
if ( map is null ) return $"no MapInstance in {Game.ActiveScene?.Name} (privatized={privatized})";
privatized = Math.Max( privatized, PrivatizeLobbies() );
if ( map.MapName != "mount://votv/maps/untitled_1.scene" ) map.MapName = "mount://votv/maps/untitled_1.scene";
await Task.Delay( 1000 );
while ( !(map.IsLoaded && map.GameObject.Children.Any( c => c.Name == "Landscape" )) && sw.Elapsed.TotalSeconds < 290 )
{
	cancellationToken.ThrowIfCancellationRequested();
	privatized = Math.Max( privatized, PrivatizeLobbies() );
	await Task.Delay( 1000 );
}
privatized = Math.Max( privatized, PrivatizeLobbies() );
var names = string.Join( ", ", map.GameObject.Children.Select( c => $"{c.Name}({c.Children.Count})" ).Take( 10 ) );
return $"loaded {map.IsLoaded} after {sw.Elapsed.TotalSeconds:F1}s (privatized={privatized}): {names}; total objects {Game.ActiveScene.GetAllObjects( true ).Count()}";
