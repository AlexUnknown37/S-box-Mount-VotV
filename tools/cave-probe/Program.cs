using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Votv.Caves;
using Votv.Unreal;

var pakPath = args.ElementAtOrDefault( 0 ) ?? Environment.GetEnvironmentVariable( "VOTV_PAK" )
	?? @"D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Content\Paks\VotV-WindowsNoEditor.pak";
var seed = args.Length > 1 ? int.Parse( args[1], CultureInfo.InvariantCulture ) : 42;
var clock = Stopwatch.StartNew();
using var pak = new UnrealPak( File.OpenRead( pakPath ) );
var rows = CaveTable.Read( pak );
var meshes = new Dictionary<string, MeshData>();
var straight = Load( "/Game/meshes/caves/3/newCaveSegment1_straight" );
Console.WriteLine( $"Loaded {rows.Count} rows and straight mesh in {clock.Elapsed.TotalMilliseconds:F1} ms" );
Require( rows.Count == 12 && rows["default"].Children.Count == 9 && rows["default"].Children[2] == ("flesh", 999999f), "Unexpected table or child order" );
Require( rows["dark"].HeightRule == CaveHeightRule.Down && rows["dark"].HeightPoint == -5000f
	&& rows["dark"].Material == "/Game/materials/basic/inst_splineRock_dark"
	&& rows["flesh"].Material == "/Game/materials/basic/inst_splineFlesh", "Unexpected height or material data" );

clock.Restart();
var cave = MakeCave();
var viewer = new[] { 2600f, 1300f, 0f };
var far = new[] { 1_000_000f, 1_000_000f, 1_000_000f };
Require( !cave.Step( new[] { far } ) && cave.Nodes.Count == 4, "A remote viewer advanced the cave" );
var steps = 0;
var route = new List<float[]>();
while ( steps < 300 )
{
	var tip = cave.Nodes.Where( n => n.Kind == CaveNodeKind.Point && n.Next < 0 )
		.MinBy( n => Vector3.DistanceSquared( Vector( viewer ), Vector( n.Position ) ) );
	if ( tip is null ) break;
	viewer = tip.Position;
	Require( cave.Step( new[] { far, viewer } ), "A viewer at a tip could not advance it" );
	route.Add( viewer );
	steps++;
}
Console.WriteLine( $"Seed {seed}: {steps} steps in {clock.Elapsed.TotalMilliseconds:F1} ms" );
Require( steps == 300, "Cave frontier exhausted early for this seed" );

var replay = MakeCave();
foreach ( var point in route ) Require( replay.Step( new[] { far, point } ), "Replay stopped early" );
Require( cave.Nodes.Count == replay.Nodes.Count, "Replay node count differs" );
foreach ( var a in cave.Nodes )
{
	var b = replay.Nodes[a.Id];
	Require( a.Parent == b.Parent && a.Next == b.Next && a.Kind == b.Kind && a.Row == b.Row
		&& a.Scale == b.Scale && a.TangentStrength == b.TangentStrength && a.NoSeam == b.NoSeam
		&& a.Position.SequenceEqual( b.Position ) && a.Rotation.SequenceEqual( b.Rotation ), $"Replay diverged at node {a.Id}" );
}
Console.WriteLine( $"Deterministic replay matched all {cave.Nodes.Count} nodes" );

Console.WriteLine( "Row counts (Point / Split / Cap)" );
foreach ( var group in cave.Nodes.GroupBy( n => n.Row ).OrderBy( g => g.Key, StringComparer.Ordinal ) )
	PrintCounts( group.Key, group );
PrintCounts( "Total", cave.Nodes );

clock.Restart();
var boundsMin = new Vector3( float.PositiveInfinity );
var boundsMax = new Vector3( float.NegativeInfinity );
var vertices = 0;
var triangles = 0;
var bent = new Dictionary<int, MeshData>();
var obj = Path.Combine( Directory.CreateTempSubdirectory( "votv-cave-" ).FullName, "cave.obj" );
using ( var writer = new StreamWriter( obj ) )
{
	writer.WriteLine( "# VotV runtime cave in Unreal centimeters (X forward, Z up)" );
	foreach ( var node in cave.Nodes )
	{
		if ( node.Next >= 0 )
		{
			var mesh = CaveMesh.BendSegment( straight, node, cave.Nodes[node.Next] );
			bent.Add( node.Id, mesh );
			WriteMesh( writer, $"tunnel_{node.Id}_{node.Row}", mesh, UMatrix.Identity );
		}
		foreach ( var (path, transform) in CaveMesh.Parts( node ) )
			WriteMesh( writer, $"part_{node.Id}_{Path.GetFileName( path )}", Load( path ), transform );
	}
}
Console.WriteLine( $"Mesh bounds (cm): {Format( boundsMin )} to {Format( boundsMax )}" );
Console.WriteLine( $"Wrote {bent.Count} tunnels, {vertices:N0} vertices, {triangles:N0} triangles in {clock.Elapsed.TotalMilliseconds:F1} ms" );
Console.WriteLine( $"OBJ: {obj}" );

clock.Restart();
var xs = Enumerable.Range( 0, straight.VertexCount ).Select( i => straight.Positions[i * 3] ).ToArray();
var minX = xs.Min();
var maxX = xs.Max();
var startRim = Enumerable.Range( 0, xs.Length ).Where( i => xs[i] - minX < 0.01f ).ToArray();
var endRim = Enumerable.Range( 0, xs.Length ).Where( i => maxX - xs[i] < 0.01f ).ToArray();
var maxGap = 0f;
var joins = 0;
foreach ( var (id, mesh) in bent )
{
	if ( !bent.TryGetValue( cave.Nodes[id].Next, out var next ) ) continue;
	var ends = endRim.Select( i => Vector( mesh.Positions, i * 3 ) ).Distinct().ToArray();
	var starts = startRim.Select( i => Vector( next.Positions, i * 3 ) ).Distinct().ToArray();
	maxGap = MathF.Max( maxGap, MathF.Max( RimGap( ends, starts ), RimGap( starts, ends ) ) );
	joins++;
}
Console.WriteLine( $"Checked {joins} tunnel-to-tunnel joins in {clock.Elapsed.TotalMilliseconds:F1} ms. Max rim gap: {maxGap:F4} cm" );
Require( joins > 0 && maxGap <= 3f, "Adjacent tunnel rims did not join within 3 cm" );

CaveGrower MakeCave() => new( rows, seed, new[] { 2600f, 1300f, 0f }, new float[3], 2.5f );

MeshData Load( string path )
{
	if ( !meshes.TryGetValue( path, out var mesh ) )
	{
		mesh = StaticMeshReader.Read( new UnrealPackage( pak, "VotV/Content/" + path[6..] ) );
		meshes.Add( path, mesh );
	}
	return mesh;
}

void WriteMesh( StreamWriter writer, string name, MeshData mesh, UMatrix m )
{
	writer.WriteLine( $"o {name}" );
	for ( var i = 0; i < mesh.VertexCount; i++ )
	{
		var p = Vector( mesh.Positions, i * 3 );
		var x = p.X;
		var y = p.Y;
		var z = p.Z;
		var world = new Vector3( x * m.M00 + y * m.M10 + z * m.M20 + m.TX,
			x * m.M01 + y * m.M11 + z * m.M21 + m.TY, x * m.M02 + y * m.M12 + z * m.M22 + m.TZ );
		Require( float.IsFinite( world.LengthSquared() ), "Non-finite OBJ vertex" );
		boundsMin = Vector3.Min( boundsMin, world );
		boundsMax = Vector3.Max( boundsMax, world );
		writer.WriteLine( FormattableString.Invariant( $"v {world.X:R} {world.Y:R} {world.Z:R}" ) );
	}
	for ( var i = 0; i < mesh.Indices.Length; i += 3 )
		writer.WriteLine( $"f {vertices + mesh.Indices[i] + 1} {vertices + mesh.Indices[i + 2] + 1} {vertices + mesh.Indices[i + 1] + 1}" );
	vertices += mesh.VertexCount;
	triangles += mesh.Indices.Length / 3;
}

static Vector3 Vector( float[] xyz, int i = 0 ) => new( xyz[i], xyz[i + 1], xyz[i + 2] );
static string Format( Vector3 v ) => FormattableString.Invariant( $"({v.X:F2}, {v.Y:F2}, {v.Z:F2})" );
static float RimGap( Vector3[] a, Vector3[] b ) => MathF.Sqrt( a.Max( p => b.Min( q => Vector3.DistanceSquared( p, q ) ) ) );

static void PrintCounts( string label, IEnumerable<CaveNode> nodes ) => Console.WriteLine( $"  {label,-15} {nodes.Count( n => n.Kind == CaveNodeKind.Point ),3} / {nodes.Count( n => n.Kind == CaveNodeKind.Split ),3} / {nodes.Count( n => n.Kind == CaveNodeKind.Cap ),3}" );

static void Require( bool condition, string message )
{
	if ( !condition ) throw new InvalidOperationException( message );
}
