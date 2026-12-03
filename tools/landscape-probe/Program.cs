using Votv.Unreal;

// Self-check for the terrain shader's inputs on the overworld.
// dotnet run -c Release --project tools/landscape-probe -- <pak>
using var pak = new UnrealPak( File.OpenRead( args[0] ) );
var map = new UnrealPackage( pak, "VotV/Content/maps/untitled_1" );
var components = new WorldReader( pak, map ).Read().LandscapeComponents;

string ToPak( string path ) => path switch
{
	null => null,
	_ when path.StartsWith( "/Game/" ) => "VotV/Content/" + path[6..],
	_ when path.StartsWith( "/Engine/" ) => "Engine/Content/" + path[8..],
	_ => null,
};
var textures = LandscapeAlbedo.ReadTextures( pak, components[0].Material, ToPak );
foreach ( var name in new[] { "tex_grass", "tex_gravel", "tex_dirt", "tex_sand", "tex_rock", "tex_forestFloor", "tex_grassdry",
	"tex_grass_h", "tex_gravel_h", "tex_dirt_h", "tex_sand_h", "tex_rock_h" } )
	Check( textures.ContainsKey( name ), $"no texture for {name}" );
foreach ( var path in new[] { "/Engine/MapTemplates/TilingNoise05", "/Engine/EngineMaterials/T_Default_MacroVariation" } )
	Check( pak.Exists( ToPak( path ) + ".uasset" ), $"missing {path}" );

var painted = new long[4];
var splats = new Dictionary<(int X, int Y), (byte[] Pixels, int Size)>();
var heightmaps = new Dictionary<int, TextureData>();
var holes = 0;
foreach ( var c in components )
{
	var weights = LandscapeReader.ReadWeights( map, c );
	Check( weights.Keys.All( k => k is "grass_LayerInfo" or "gravel_LayerInfo" or "dirt_LayerInfo" or "sand_LayerInfo" or "rock_LayerInfo" ),
		"a painted layer has no splat channel: " + string.Join( ",", weights.Keys ) );
	var size = c.ComponentSizeQuads + 1;
	var splat = LandscapeAlbedo.Splat( size, weights );
	for ( var i = 0; i < splat.Length; i += 4 )
	{
		Check( splat[i] + splat[i + 1] + splat[i + 2] + splat[i + 3] <= 255, "splat shares exceed the whole" );
		for ( var k = 0; k < 4; k++ ) painted[k] += splat[i + k];
	}
	splats.Add( (c.SectionBaseX, c.SectionBaseY), (splat, size) );
	if ( c.Layers.Any( l => l.Layer == "DataLayer" ) ) holes += LandscapeReader.Read( map, c, heightmaps ).Holes?.Count( h => h ) ?? 0;
}
Check( painted.All( p => p > 0 ), "a splat channel is never painted" );
Check( holes > 0, "no landscape visibility holes decoded" );

// Neighbouring components share their edge vertices, so their splat maps must agree there (no seams)
int compared = 0, differ = 0;
foreach ( var ((x, y), (a, size)) in splats )
{
	var quads = size - 1;
	if ( splats.TryGetValue( (x + quads, y), out var right ) )
		for ( var v = 0; v < size; v++ ) Compare( a, (v * size + quads) * 4, right.Pixels, v * size * 4 );
	if ( splats.TryGetValue( (x, y + quads), out var below ) )
		for ( var v = 0; v < size; v++ ) Compare( a, (quads * size + v) * 4, below.Pixels, v * 4 );
}
Console.WriteLine( $"{components.Count} splat maps, {splats.Values.Sum( s => (long)s.Pixels.Length ) / 1048576.0:F1} MB; " +
	$"weight totals gravel/dirt/sand/rock {string.Join( "/", painted.Select( p => p / 255 ) )}; {holes} hole vertices; " +
	$"shared edge bytes differing {differ}/{compared}" );

void Compare( byte[] a, int ai, byte[] b, int bi )
{
	for ( var k = 0; k < 4; k++ )
	{
		compared++;
		if ( Math.Abs( a[ai + k] - b[bi + k] ) > 2 ) differ++;
	}
}

static void Check( bool ok, string what )
{
	if ( !ok ) throw new InvalidDataException( what );
}
