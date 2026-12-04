using Votv.Unreal;

// Self-check for the VotV mount's Unreal readers, run outside s&box against the real pak.
// usage: probe [pak] [command] ; commands: meshes (default), dump <package path>
var pakPath = args.Length > 0 && args[0].EndsWith( ".pak" ) ? args[0]
	: @"D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Content\Paks\VotV-WindowsNoEditor.pak";
var rest = args.SkipWhile( a => a.EndsWith( ".pak" ) ).ToArray();
var command = rest.FirstOrDefault() ?? "meshes";

using var pak = new UnrealPak( File.OpenRead( pakPath ) );
Console.WriteLine( $"pak v{pak.Version}: {pak.Files.Count} files" );

if ( command == "audioinventory" )
{
	AudioInventory.Run( pak, rest[1] );
	return;
}

if ( command == "cat" ) { Console.Write( System.Text.Encoding.UTF8.GetString( pak.Read( rest[1] ) ) ); return; } // a pak text file (Config/DefaultEngine.ini)
if ( command == "kismet-check" ) { KismetProbe.Check( pak ); return; }
if ( command == "bp-census" ) { KismetCensusProbe.Census( pak, rest[1..] ); return; }
if ( command == "bp-cover" ) { KismetCensusProbe.Cover( pak, rest[1..] ); return; }
if ( command == "bp-plan" ) { KismetCensusProbe.Plan( pak, rest[1], rest[2..] ); return; }
if ( command == "bp-callers" ) { KismetCensusProbe.Callers( pak, rest[1] ); return; }
if ( command == "kismet-test" ) { Environment.ExitCode = KismetTest.Run( pak ); return; }
if ( command == "bp-disasm" ) { KismetProbe.Disasm( pak, rest[1], rest.Length > 2 ? rest[2] : null ); return; }

if ( command == "dump" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	Console.WriteLine( $"names {pkg.Names.Length}, imports {pkg.Imports.Count}, exports {pkg.Exports.Count}, bulkStart {pkg.BulkDataStartOffset}" );
	foreach ( var i in pkg.Imports ) Console.WriteLine( $"  import {i.ClassName} {i.ObjectName} outer {i.OuterIndex}" );
	foreach ( var e in pkg.Exports )
	{
		Console.WriteLine( $"  export {e.ClassName} {e.ObjectName} @{e.SerialOffset}+{e.SerialSize}" );
		try
		{
			var r = pkg.ExportReader( e );
			var bag = PropertyReader.ReadTagged( pkg, r );
			Print( bag, "    " );
			Console.WriteLine( $"    -- {r.Length - r.Position} bytes of native data after properties" );
		}
		catch ( Exception ex ) { Console.WriteLine( $"    !! {ex.Message}" ); }
	}
	if ( pkg.FindExport( "StaticMesh" ) is not null )
	{
		var m = StaticMeshReader.Read( pkg );
		Console.WriteLine( $"mesh: {m.VertexCount} verts, {m.Indices.Length / 3} tris, {m.UVChannels} uv, colors {m.Colors is not null}, body {pkg.ObjectName( m.BodySetupIndex )}" );
		foreach ( var s in m.Sections ) Console.WriteLine( $"  section mat {s.MaterialIndex} first {s.FirstIndex} tris {s.NumTriangles}" );
		foreach ( var s in m.Materials ) Console.WriteLine( $"  material {s.MaterialIndex} {s.SlotName} {s.MaterialPackage} ({s.MaterialName})" );
		float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
		for ( var i = 0; i < m.VertexCount; i++ ) { minX = Math.Min( minX, m.Positions[i * 3] ); maxX = Math.Max( maxX, m.Positions[i * 3] ); minZ = Math.Min( minZ, m.Positions[i * 3 + 2] ); maxZ = Math.Max( maxZ, m.Positions[i * 3 + 2] ); }
		Console.WriteLine( $"  x {minX}..{maxX} z {minZ}..{maxZ}; n0 {m.Normals[0]:F2},{m.Normals[1]:F2},{m.Normals[2]:F2} uv0 {m.UVs[0]:F3},{m.UVs[1]:F3}" );
	}
	return;
}

if ( command == "winding" )
{
	foreach ( var path in rest.Skip( 1 ) )
	{
		var m = StaticMeshReader.Read( new UnrealPackage( pak, path ) );
		int pos = 0, neg = 0;
		for ( var t = 0; t < m.Indices.Length; t += 3 )
		{
			int a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2];
			float ax = m.Positions[b*3]-m.Positions[a*3], ay = m.Positions[b*3+1]-m.Positions[a*3+1], az = m.Positions[b*3+2]-m.Positions[a*3+2];
			float bx = m.Positions[c*3]-m.Positions[a*3], by = m.Positions[c*3+1]-m.Positions[a*3+1], bz = m.Positions[c*3+2]-m.Positions[a*3+2];
			float cx = ay*bz-az*by, cy = az*bx-ax*bz, cz = ax*by-ay*bx;
			float d = cx*(m.Normals[a*3]+m.Normals[b*3]+m.Normals[c*3]) + cy*(m.Normals[a*3+1]+m.Normals[b*3+1]+m.Normals[c*3+1]) + cz*(m.Normals[a*3+2]+m.Normals[b*3+2]+m.Normals[c*3+2]);
			if ( d > 1e-3f ) pos++; else if ( d < -1e-3f ) neg++;
		}
		Console.WriteLine( $"{path}: cross.n positive {pos}, negative {neg}" );
	}
	return;
}
if ( command == "textures" )
{
	var ok = 0; var formats = new Dictionary<string, int>(); var errors = new Dictionary<string, List<string>>();
	foreach ( var file in pak.Files.Keys.Where( k => k.EndsWith( ".uasset" ) ).ToList() )
	{
		var path = file[..^7];
		UnrealPackage pkg;
		try { pkg = new UnrealPackage( pak, path ); } catch { continue; }
		if ( pkg.FindExport( "Texture2D" ) is null ) continue;
		try
		{
			var t = TextureReader.Read( pkg );
			var key = $"{t.Format} srgb={t.SRGB} {t.CompressionSettings}";
			formats[key] = formats.GetValueOrDefault( key ) + 1; ok++;
		}
		catch ( Exception ex ) { Add( errors, ex.GetType().Name + ": " + System.Text.RegularExpressions.Regex.Replace( ex.Message.Replace( path, "" ), @"\d+", "#" ), path ); }
	}
	Console.WriteLine( $"textures ok: {ok}" );
	foreach ( var (k, v) in formats.OrderByDescending( x => x.Value ) ) Console.WriteLine( $"  {v,5} {k}" );
	foreach ( var (msg, list) in errors.OrderByDescending( x => x.Value.Count ) ) Console.WriteLine( $"  ERR {list.Count,5} {msg}  e.g. {list[0]}" );
	return;
}
if ( command == "uvs" )
{
	var m = StaticMeshReader.Read( new UnrealPackage( pak, rest[1] ) );
	for ( var i = 0; i < m.VertexCount; i++ ) Console.WriteLine( $"{i}: pos {m.Positions[i*3]},{m.Positions[i*3+1]},{m.Positions[i*3+2]} uv {m.UVs[i*2]:F4},{m.UVs[i*2+1]:F4}" );
	Console.WriteLine( string.Join( ",", m.Indices ) );
	return;
}
if ( command == "faces" )
{
	// Flat faces whose normal is within ~18 deg of +-Y, bucketed by sign and depth (1 cm): finds a screen inside a one-material shell.
	var m = StaticMeshReader.Read( new UnrealPackage( pak, rest[1] ) );
	var buckets = new Dictionary<(int, int), (double area, float[] min, float[] max)>();
	for ( var t = 0; t < m.Indices.Length; t += 3 )
	{
		int a = m.Indices[t], b = m.Indices[t+1], c = m.Indices[t+2];
		double ux = m.Positions[b*3]-m.Positions[a*3], uy = m.Positions[b*3+1]-m.Positions[a*3+1], uz = m.Positions[b*3+2]-m.Positions[a*3+2];
		double vx = m.Positions[c*3]-m.Positions[a*3], vy = m.Positions[c*3+1]-m.Positions[a*3+1], vz = m.Positions[c*3+2]-m.Positions[a*3+2];
		double cx = uy*vz-uz*vy, cy = uz*vx-ux*vz, cz = ux*vy-uy*vx, len = Math.Sqrt( cx*cx+cy*cy+cz*cz );
		if ( len == 0 ) continue;
		var sign = Math.Sign( m.Normals[a*3+1] + m.Normals[b*3+1] + m.Normals[c*3+1] );
		if ( Math.Abs( cy ) / len < 0.95 ) continue;
		var key = (sign, (int)MathF.Round( (m.Positions[a*3+1] + m.Positions[b*3+1] + m.Positions[c*3+1]) / 3 ));
		if ( !buckets.TryGetValue( key, out var e ) ) e = (0, new[] { 1e9f, 1e9f, 1e9f }, new[] { -1e9f, -1e9f, -1e9f });
		foreach ( var v in new[] { a, b, c } )
			for ( var k = 0; k < 3; k++ ) { e.min[k] = Math.Min( e.min[k], m.Positions[v*3+k] ); e.max[k] = Math.Max( e.max[k], m.Positions[v*3+k] ); }
		e.area += len / 2;
		buckets[key] = e;
	}
	foreach ( var (k, e) in buckets.OrderByDescending( x => x.Value.area ).Take( 10 ) )
		Console.WriteLine( $"n {(k.Item1 > 0 ? "+" : "-")}Y y~{k.Item2} area {e.area:F0} x {e.min[0]:F1}..{e.max[0]:F1} y {e.min[1]:F1}..{e.max[1]:F1} z {e.min[2]:F1}..{e.max[2]:F1}" );
	return;
}
if ( command == "screen" )
{
	// Per material section: connected islands (shared vertex positions) with bbox and area-weighted normal, UE cm.
	foreach ( var path in rest.Skip( 1 ) )
	{
		var m = StaticMeshReader.Read( new UnrealPackage( pak, path ) );
		Console.WriteLine( path );
		foreach ( var s in m.Sections )
		{
			var slot = m.Materials.FirstOrDefault( x => x.MaterialIndex == s.MaterialIndex );
			var parent = new Dictionary<string, string>();
			string Key( int v ) => $"{MathF.Round( m.Positions[v*3], 2 )},{MathF.Round( m.Positions[v*3+1], 2 )},{MathF.Round( m.Positions[v*3+2], 2 )}";
			string Find( string k ) { while ( parent.TryGetValue( k, out var p ) && p != k ) k = p; return k; }
			void Union( string a, string b ) { parent.TryAdd( a, a ); parent.TryAdd( b, b ); parent[Find( a )] = Find( b ); }
			for ( var t = s.FirstIndex; t < s.FirstIndex + s.NumTriangles * 3; t += 3 )
			{ Union( Key( m.Indices[t] ), Key( m.Indices[t+1] ) ); Union( Key( m.Indices[t] ), Key( m.Indices[t+2] ) ); }
			var islands = new Dictionary<string, (float[] min, float[] max, double[] n, double area, float[] uvmin, float[] uvmax)>();
			for ( var t = s.FirstIndex; t < s.FirstIndex + s.NumTriangles * 3; t += 3 )
			{
				var root = Find( Key( m.Indices[t] ) );
				if ( !islands.TryGetValue( root, out var isl ) )
					isl = (new[] { float.MaxValue, float.MaxValue, float.MaxValue }, new[] { float.MinValue, float.MinValue, float.MinValue }, new double[3], 0, new[] { 9f, 9f }, new[] { -9f, -9f });
				int a = m.Indices[t], b = m.Indices[t+1], c = m.Indices[t+2];
				double ux = m.Positions[b*3]-m.Positions[a*3], uy = m.Positions[b*3+1]-m.Positions[a*3+1], uz = m.Positions[b*3+2]-m.Positions[a*3+2];
				double vx = m.Positions[c*3]-m.Positions[a*3], vy = m.Positions[c*3+1]-m.Positions[a*3+1], vz = m.Positions[c*3+2]-m.Positions[a*3+2];
				double cx = uy*vz-uz*vy, cy = uz*vx-ux*vz, cz = ux*vy-uy*vx, len = Math.Sqrt( cx*cx+cy*cy+cz*cz );
				// Use the stored vertex normal for the sign, the cross product for weight.
				foreach ( var v in new[] { a, b, c } )
				{
					for ( var k = 0; k < 3; k++ ) { isl.min[k] = Math.Min( isl.min[k], m.Positions[v*3+k] ); isl.max[k] = Math.Max( isl.max[k], m.Positions[v*3+k] ); }
					for ( var k = 0; k < 2; k++ ) { isl.uvmin[k] = Math.Min( isl.uvmin[k], m.UVs[v*2+k] ); isl.uvmax[k] = Math.Max( isl.uvmax[k], m.UVs[v*2+k] ); }
					for ( var k = 0; k < 3; k++ ) isl.n[k] += m.Normals[v*3+k] * len / 3;
				}
				isl.area += len / 2;
				islands[root] = isl;
			}
			Console.WriteLine( $"  section mat {s.MaterialIndex} {slot?.SlotName} ({slot?.MaterialName}) tris {s.NumTriangles} islands {islands.Count}" );
			foreach ( var isl in islands.Values.OrderByDescending( i => i.area ).Take( 4 ) )
			{
				var nl = Math.Sqrt( isl.n[0]*isl.n[0]+isl.n[1]*isl.n[1]+isl.n[2]*isl.n[2] );
				Console.WriteLine( $"    area {isl.area:F0} min {isl.min[0]:F1},{isl.min[1]:F1},{isl.min[2]:F1} max {isl.max[0]:F1},{isl.max[1]:F1},{isl.max[2]:F1} n {isl.n[0]/nl:F2},{isl.n[1]/nl:F2},{isl.n[2]/nl:F2} uv {isl.uvmin[0]:F3},{isl.uvmin[1]:F3}-{isl.uvmax[0]:F3},{isl.uvmax[1]:F3}" );
			}
		}
	}
	return;
}
if ( command == "tris" )
{
	// tris <mesh> xmin xmax ymin ymax zmin zmax: connected islands with their exact triangle ranges in a UE-cm box
	var m = StaticMeshReader.Read( new UnrealPackage( pak, rest[1] ) );
	float x0 = float.Parse( rest[2] ), x1 = float.Parse( rest[3] ), y0 = float.Parse( rest[4] ), y1 = float.Parse( rest[5] ), z0 = float.Parse( rest[6] ), z1 = float.Parse( rest[7] );
	var parent = new Dictionary<string, string>();
	string Key( int v ) => $"{MathF.Round( m.Positions[v*3], 2 )},{MathF.Round( m.Positions[v*3+1], 2 )},{MathF.Round( m.Positions[v*3+2], 2 )}";
	string Find( string k ) { while ( parent.TryGetValue( k, out var p ) && p != k ) k = p; return k; }
	void Union( string a, string b ) { parent.TryAdd( a, a ); parent.TryAdd( b, b ); parent[Find( a )] = Find( b ); }
	var inBox = new List<(int T, int Mat)>();
	foreach ( var s in m.Sections )
		for ( var t = s.FirstIndex / 3; t < s.FirstIndex / 3 + s.NumTriangles; t++ )
		{
			int a = m.Indices[t*3], b = m.Indices[t*3+1], c = m.Indices[t*3+2];
			float cx = (m.Positions[a*3]+m.Positions[b*3]+m.Positions[c*3])/3f, cy = (m.Positions[a*3+1]+m.Positions[b*3+1]+m.Positions[c*3+1])/3f, cz = (m.Positions[a*3+2]+m.Positions[b*3+2]+m.Positions[c*3+2])/3f;
			if ( cx < x0 || cx > x1 || cy < y0 || cy > y1 || cz < z0 || cz > z1 ) continue;
			inBox.Add( (t, s.MaterialIndex) );
			Union( Key( a ), Key( b ) ); Union( Key( a ), Key( c ) );
		}
	var groups = inBox.GroupBy( x => Find( Key( m.Indices[x.T*3] ) ) );
	foreach ( var g in groups )
	{
		var tris = g.Select( x => x.T ).OrderBy( t => t ).ToList();
		var ranges = new List<(int F, int C)>();
		foreach ( var t in tris )
			if ( ranges.Count > 0 && ranges[^1].F + ranges[^1].C == t ) ranges[^1] = (ranges[^1].F, ranges[^1].C + 1);
			else ranges.Add( (t, 1) );
		float[] lo = { 1e9f, 1e9f, 1e9f }, hi = { -1e9f, -1e9f, -1e9f };
		foreach ( var t in tris ) for ( var k = 0; k < 3; k++ )
		{ int v = m.Indices[t*3+k]; for ( var j = 0; j < 3; j++ ) { lo[j] = Math.Min( lo[j], m.Positions[v*3+j] ); hi[j] = Math.Max( hi[j], m.Positions[v*3+j] ); } }
		var cx = (lo[0]+hi[0])/2; var cy = (lo[1]+hi[1])/2; var cz = (lo[2]+hi[2])/2;
		Console.WriteLine( $"mat {g.First().Mat} tris {tris.Count,3} ctr ({cx:F2},{cy:F2},{cz:F2}) sz ({hi[0]-lo[0]:F2},{hi[1]-lo[1]:F2},{hi[2]-lo[2]:F2}) ranges: {string.Join( ", ", ranges.Select( r => $"({r.F}, {r.C})" ) )}" );
	}
	return;
}
if ( command == "hulls" )
{
	// hulls <mesh> [xmin xmax ymin ymax zmin zmax]: sections with their collision flag and bounds, then the cooked simple collision (UE cm)
	var pkg = new UnrealPackage( pak, rest[1] );
	var m = StaticMeshReader.Read( pkg );
	var body = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[m.BodySetupIndex - 1] ) );
	Console.WriteLine( $"trace flag {body.Get<string>( "CollisionTraceFlag" ) ?? "(default)"}" );
	foreach ( var s in m.Sections )
	{
		float[] lo = { 1e9f, 1e9f, 1e9f }, hi = { -1e9f, -1e9f, -1e9f };
		for ( var i = s.FirstIndex; i < s.FirstIndex + s.NumTriangles * 3; i++ )
			for ( var k = 0; k < 3; k++ ) { lo[k] = Math.Min( lo[k], m.Positions[m.Indices[i] * 3 + k] ); hi[k] = Math.Max( hi[k], m.Positions[m.Indices[i] * 3 + k] ); }
		Console.WriteLine( $"section mat {s.MaterialIndex} {m.Materials.FirstOrDefault( x => x.MaterialIndex == s.MaterialIndex )?.MaterialName} tris {s.NumTriangles} collision {s.EnableCollision} x {lo[0]:F0}..{hi[0]:F0} y {lo[1]:F0}..{hi[1]:F0} z {lo[2]:F0}..{hi[2]:F0}" );
	}
	var box = rest.Skip( 2 ).Select( float.Parse ).ToArray();
	var agg = body.Struct( "AggGeom" );
	var n = 0;
	foreach ( var convex in agg?.Array( "ConvexElems" ).OfType<PropertyBag>() ?? [] )
	{
		var v = convex.Array( "VertexData" ).OfType<float[]>().ToList();
		var lo = Enumerable.Range( 0, 3 ).Select( k => v.Min( p => p[k] ) ).ToArray();
		var hi = Enumerable.Range( 0, 3 ).Select( k => v.Max( p => p[k] ) ).ToArray();
		var i = n++;
		if ( box.Length == 6 && (hi[0] < box[0] || lo[0] > box[1] || hi[1] < box[2] || lo[1] > box[3] || hi[2] < box[4] || lo[2] > box[5]) ) continue;
		Console.WriteLine( $"hull {i} verts {v.Count} x {lo[0]:F0}..{hi[0]:F0} y {lo[1]:F0}..{hi[1]:F0} z {lo[2]:F0}..{hi[2]:F0} transform {Fmt( convex.Struct( "Transform" )?.Get<float[]>( "Translation" ) )}" );
	}
	foreach ( var kind in new[] { "BoxElems", "SphereElems", "SphylElems" } )
		foreach ( var e in agg?.Array( kind ).OfType<PropertyBag>() ?? [] ) { Console.WriteLine( kind ); Print( e, "  " ); }
	return;
}
if ( command == "files" )
{
	// files <regex>: pak entries whose path matches
	var filter = new System.Text.RegularExpressions.Regex( rest[1], System.Text.RegularExpressions.RegexOptions.IgnoreCase );
	foreach ( var file in pak.Files.Keys.Where( k => filter.IsMatch( k ) ) ) Console.WriteLine( file );
	return;
}
if ( command == "datatable" )
{
	// datatable <package>: every row of a DataTable
	var pkg = new UnrealPackage( pak, rest[1] );
	var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) );
	PropertyReader.ReadTagged( pkg, r );
	PropertyReader.SkipObjectGuid( r );
	var rows = r.I32();
	for ( var i = 0; i < rows; i++ )
	{
		Console.WriteLine( $"row {pkg.Name( r )}" );
		Print( PropertyReader.ReadTagged( pkg, r ), "    " );
	}
	return;
}
if ( command == "mirrored" )
{
	// mirrored <package>: placements whose world transform has a negative determinant
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	static float Det( UMatrix m ) => m.M00 * (m.M11 * m.M22 - m.M12 * m.M21) - m.M01 * (m.M10 * m.M22 - m.M12 * m.M20) + m.M02 * (m.M10 * m.M21 - m.M11 * m.M20);
	var hits = w.Meshes.SelectMany( p => p.Transforms.Where( t => Det( t ) < 0 ).Select( t => (p, t) ) ).ToList();
	Console.WriteLine( $"mirrored {hits.Count} of {w.Meshes.Sum( p => p.Transforms.Count )} instances, {hits.Select( h => h.p.Mesh ).Distinct().Count()} meshes" );
	foreach ( var g in hits.GroupBy( h => h.p.Mesh ).OrderByDescending( g => g.Count() ).Take( 25 ) ) Console.WriteLine( $"  {g.Count(),5} {g.Key} e.g. {g.First().p.Owner} single={g.First().p.Transforms.Count == 1}" );
	return;
}
if ( command == "skel" )
{
	// skel <package>...: SkeletalMeshReader self-check (LOD0 bind pose as static geometry)
	foreach ( var path in rest.Skip( 1 ) )
	{
		var m = SkeletalMeshReader.Read( new UnrealPackage( pak, path ) );
		float[] lo = { float.MaxValue, float.MaxValue, float.MaxValue }, hi = { float.MinValue, float.MinValue, float.MinValue };
		for ( var i = 0; i < m.VertexCount; i++ ) for ( var k = 0; k < 3; k++ ) { lo[k] = Math.Min( lo[k], m.Positions[i * 3 + k] ); hi[k] = Math.Max( hi[k], m.Positions[i * 3 + k] ); }
		var unitNormals = Enumerable.Range( 0, m.VertexCount ).Count( i => MathF.Abs( MathF.Sqrt( m.Normals[i*3]*m.Normals[i*3] + m.Normals[i*3+1]*m.Normals[i*3+1] + m.Normals[i*3+2]*m.Normals[i*3+2] ) - 1 ) < 0.05f );
		Console.WriteLine( $"{path}: {m.VertexCount} verts, {m.Indices.Length / 3} tris, {m.UVChannels} uv, unit normals {unitNormals}/{m.VertexCount}" );
		Console.WriteLine( $"  bounds x {lo[0]:F1}..{hi[0]:F1} y {lo[1]:F1}..{hi[1]:F1} z {lo[2]:F1}..{hi[2]:F1}; uv0 {m.UVs[0]:F3},{m.UVs[1]:F3}" );
		foreach ( var s in m.Sections ) Console.WriteLine( $"  section mat {s.MaterialIndex} first {s.FirstIndex} tris {s.NumTriangles}" );
		foreach ( var s in m.Materials ) Console.WriteLine( $"  material {s.MaterialIndex} {s.MaterialPackage}" );
		foreach ( var s in m.Sections )
		{
			var verts = m.Indices.Skip( s.FirstIndex ).Take( s.NumTriangles * 3 ).Distinct().ToList();
			var hist = verts.GroupBy( v => ((int)MathF.Floor( m.Positions[v * 3 + 1] / 50 ) * 50, (int)MathF.Floor( m.Positions[v * 3 + 2] / 50 ) * 50) ).OrderBy( g => g.Key ).Select( g => $"y{g.Key.Item1}/z{g.Key.Item2}:{g.Count()}" );
			Console.WriteLine( $"  section {s.MaterialIndex} y/z buckets: {string.Join( " ", hist )}" );
		}
	}
	return;
}
if ( command == "slice" )
{
	// slice <skeletal package> <zmin> <zmax> [|x| max]: bind-pose extent of the vertices in a height band (Unreal cm)
	var m = SkeletalMeshReader.Read( new UnrealPackage( pak, rest[1] ) );
	float z0 = float.Parse( rest[2] ), z1 = float.Parse( rest[3] ), xMax = rest.Length > 4 ? float.Parse( rest[4] ) : float.MaxValue;
	float[] lo = { float.MaxValue, float.MaxValue, float.MaxValue }, hi = { float.MinValue, float.MinValue, float.MinValue };
	var count = 0;
	for ( var i = 0; i < m.VertexCount; i++ )
	{
		float x = m.Positions[i * 3], z = m.Positions[i * 3 + 2];
		if ( z < z0 || z > z1 || MathF.Abs( x ) > xMax ) continue;
		count++;
		for ( var k = 0; k < 3; k++ ) { lo[k] = Math.Min( lo[k], m.Positions[i * 3 + k] ); hi[k] = Math.Max( hi[k], m.Positions[i * 3 + k] ); }
	}
	Console.WriteLine( $"{count} verts: x {lo[0]:F1}..{hi[0]:F1} y {lo[1]:F1}..{hi[1]:F1} z {lo[2]:F1}..{hi[2]:F1}" );
	return;
}
if ( command == "anim" )
{
	// anim <mesh> <anim...>: verify SkeletalMeshReader.ReadSkinned + SkeletonReader + AnimSequenceReader and print bone & posed bounds
	var mesh = SkeletalMeshReader.ReadSkinned( new UnrealPackage( pak, rest[1] ) );
	Console.WriteLine( $"{rest[1]}: {mesh.Skeleton.Bones.Count} bones, {mesh.Geometry.VertexCount} verts" );
	foreach ( var (b, idx) in mesh.Skeleton.Bones.Select( ( b, i ) => (b, i) ) )
		if ( idx < 25 || b.Name.Contains( "head", StringComparison.OrdinalIgnoreCase ) || b.Name.Contains( "neck", StringComparison.OrdinalIgnoreCase ) || b.Name.Contains( "ear", StringComparison.OrdinalIgnoreCase ) || b.Name.Contains( "wheel", StringComparison.OrdinalIgnoreCase ) || b.Name.Contains( "face", StringComparison.OrdinalIgnoreCase ) )
			Console.WriteLine( $"  bone[{idx}] {b.Name} (parent {b.ParentIndex}) t=({b.BindPose.Translation.X:F1},{b.BindPose.Translation.Y:F1},{b.BindPose.Translation.Z:F1})" );
	foreach ( var animPath in rest.Skip( 2 ) )
	{
		var seq = AnimSequenceReader.Read( new UnrealPackage( pak, animPath ) );
		var skPath = seq.SkeletonPath.Replace( "/Game/", "VotV/Content/" );
		var dot = skPath.LastIndexOf( '.' ); if ( dot > skPath.LastIndexOf( '/' ) ) skPath = skPath[..dot];
		var src = SkeletonReader.Read( new UnrealPackage( pak, skPath ) );
		var matched = 0;
		foreach ( var tr in seq.Tracks )
		{
			var b = src.Bones[tr.SkeletonBoneIndex];
			if ( !mesh.Skeleton.NameToIndex.TryGetValue( b.Name, out var target ) ) continue;
			var tp = mesh.Skeleton.Bones[target].ParentIndex;
			var sp = b.ParentIndex;
			if ( (sp < 0) != (tp < 0) || (sp >= 0 && !string.Equals( src.Bones[sp].Name, mesh.Skeleton.Bones[tp].Name, StringComparison.OrdinalIgnoreCase )) ) continue;
			matched++;
		}
		Console.WriteLine( $"  anim {animPath}: dur={seq.Duration:F2}s frames={seq.FrameCount} tracks={seq.Tracks.Count} matched={matched} additive={seq.AdditiveType ?? "none"}" );
		if ( animPath.EndsWith( "kerfus_Anim", StringComparison.OrdinalIgnoreCase ) )
		{
			var trackMap = new AnimSequenceData.Track[mesh.Skeleton.Bones.Count];
			foreach ( var tr in seq.Tracks )
			{
				var b = src.Bones[tr.SkeletonBoneIndex];
				if ( mesh.Skeleton.NameToIndex.TryGetValue( b.Name, out var ti ) ) trackMap[ti] = tr;
			}
			foreach ( var frac in new[] { 0f, .1f, .25f, .5f, .75f, .9f, 1f } )
			{
				var t = seq.Duration * frac;
				var comp = new BonePose[mesh.Skeleton.Bones.Count];
				float maxX = 0;
				for ( var i = 0; i < comp.Length; i++ )
				{
					var bind = mesh.Skeleton.Bones[i].BindPose;
					var loc = trackMap[i] is { } tr ? seq.Sample( tr, t, bind ) : bind;
					var p = mesh.Skeleton.Bones[i].ParentIndex;
					if ( p < 0 ) comp[i] = loc;
					else
					{
						var a = comp[p];
						comp[i] = new( System.Numerics.Quaternion.Normalize( a.Rotation * loc.Rotation ),
							System.Numerics.Vector3.Transform( loc.Translation * a.Scale, a.Rotation ) + a.Translation, loc.Scale * a.Scale );
					}
					maxX = MathF.Max( maxX, MathF.Abs( comp[i].Translation.X ) );
				}
				Console.WriteLine( $"    t={t:F2}s ({frac * 100:F0}%): maxBone|X|={maxX:F1}cm  arm5R=({comp[11].Translation.X:F1},{comp[11].Translation.Y:F1},{comp[11].Translation.Z:F1})  door1R=({comp[13].Translation.X:F1},{comp[13].Translation.Y:F1},{comp[13].Translation.Z:F1})" );
			}
		}
	}
	return;
}
if ( command == "interactives" )
{
	// interactives <map>: what WorldReader extracts for doors, keypads, switches, the garage, skeletal meshes and prop notes/loot
	var pkg = new UnrealPackage( pak, rest[1] );
	var wr = new WorldReader( pak, pkg );
	var w = wr.Read();
	string V( float[] v ) => v is null ? "-" : string.Join( ",", v.Select( x => x.ToString( "F0" ) ) );
	foreach ( var d in w.Doors ) Console.WriteLine( $"door {d.Name} key={d.Key} active={d.Active} jammed={d.Jammed} card={d.Keycard} at {d.Transform.TX:F0},{d.Transform.TY:F0},{d.Transform.TZ:F0} slideL {V( d.SlideL )} sensor ext {V( d.SensorExtent )}" );
	foreach ( var k in w.Keypads ) Console.WriteLine( $"keypad {k.Name} door={k.DoorKey} pass={k.Password} -> {(w.Doors.Any( d => d.Key == k.DoorKey ) ? "linked" : "NO DOOR")}" );
	foreach ( var c in w.Controls ) Console.WriteLine( $"control {c.Class} {c.Name} key={c.Key} -> {string.Join( ",", c.Targets )} (lights matched {c.Targets.Count( t => w.Lights.Any( l => l.Owner == t ) )})" );
	foreach ( var g in w.Garages ) Console.WriteLine( $"garage {g.Name} box at {g.Box.TX:F0},{g.Box.TY:F0},{g.Box.TZ:F0} ext {V( g.Extent )}" );
	foreach ( var s in w.SkeletalMeshes ) Console.WriteLine( $"skeletal {s.Owner}.{s.Component} {s.Mesh}" );
	var notes = w.Props.Values.Where( p => p.Text != null ).ToList();
	Console.WriteLine( $"props {w.Props.Count}, with text {notes.Count}, with loot {w.Props.Values.Count( p => p.Loot != null )}" );
	foreach ( var p in notes.Take( 12 ) ) Console.WriteLine( $"  note {p.Class} {p.Name}: {p.Text.Replace( '\n', '|' )[..Math.Min( 90, p.Text.Length )]}" );
	foreach ( var p in w.Props.Values.Where( p => p.Loot != null ).Take( 6 ) ) Console.WriteLine( $"  loot {p.Name} {p.Loot}: {string.Join( ", ", p.Items )}" );
	foreach ( var warn in wr.Warnings.Take( 10 ) ) Console.WriteLine( "WARN " + warn );
	return;
}
if ( command == "piles" )
{
	// piles <map>: VotV trash piles WorldReader extracts (spawner-baked and placed), by type, and the instaBreak props
	var w = new WorldReader( pak, new UnrealPackage( pak, rest[1] ) ).Read();
	Console.WriteLine( $"piles {w.GarbagePiles.Count}: {w.GarbagePiles.Count( p => p.FromSpawner )} from {w.GarbagePiles.Where( p => p.FromSpawner ).Select( p => p.Owner ).Distinct().Count()} spawners, {w.GarbagePiles.Count( p => !p.FromSpawner )} placed" );
	foreach ( var g in w.GarbagePiles.GroupBy( p => p.Type ).OrderBy( g => g.Key ) ) Console.WriteLine( $"  type {g.Key,2} {ActorRules.ChipPileName( g.Key ),-12} {g.Count(),4}  {g.First().Mesh}" );
	foreach ( var p in w.GarbagePiles.Where( p => !p.FromSpawner ).Take( 3 ).Concat( w.GarbagePiles.Where( p => p.FromSpawner ).Take( 2 ) ) )
	{
		var t = p.Transform;
		Console.WriteLine( $"  {p.Owner} at {t.TX:F0},{t.TY:F0},{t.TZ:F1} up {t.M20:F2},{t.M21:F2},{t.M22:F2} sx {MathF.Sqrt( t.M00 * t.M00 + t.M01 * t.M01 + t.M02 * t.M02 ):F2}" );
	}
	foreach ( var (name, t) in w.Broken ) Console.WriteLine( $"broken {name} at {t.TX:F0},{t.TY:F0},{t.TZ:F1}" );
	Console.WriteLine( $"meshes of broken/piles left: {w.Meshes.Count( m => w.Broken.Any( b => b.Name == m.Root ) || m.OwnerClass is "actorChipPile_C" or "garbagePileSpawner_C" )}" );
	return;
}
if ( command == "safe" )
{
	// safe [map]: self-checks SafeDial (prop_safeDoor_C) by dialling codes the VotV way, then lists the map's safes and doors
	static (SafeDial.Step Last, bool Ticked) Dial( SafeDial dial, string code, string password )
	{
		dial.Enter();
		var (last, ticked) = (SafeDial.Step.None, true);
		foreach ( var digit in code )
		{
			// Turning the way it last went never enters a number; the first notch back enters the one shown.
			var (step, turned) = (SafeDial.Step.None, false);
			while ( dial.Number != digit - '0' ) (step, turned) = (dial.Scroll( dial.Dir, password ), true);
			if ( turned && !step.HasFlag( SafeDial.Step.Correct ) ) ticked = false;
			last = dial.Scroll( !dial.Dir, password );
		}
		return (last, ticked);
	}
	var safeDial = new SafeDial();
	var right = Dial( safeDial, "90909090", "90909090" );
	var opened = right.Last.HasFlag( SafeDial.Step.Opened ) && right.Ticked && safeDial.Pass == "90909090";
	var wrong = Dial( safeDial, "90909091", "90909090" );
	var reset = wrong.Last.HasFlag( SafeDial.Step.Reset ) && safeDial.Pass == "" && !safeDial.Dir && safeDial.Number is 1 or 9;
	var random = SafeDial.NewPassword();
	var rolled = random.Length == 8 && random.All( char.IsDigit ) && Dial( safeDial, random, random ) is { Ticked: true } r && r.Last.HasFlag( SafeDial.Step.Opened );
	var anim = SafeDial.OpenAnim( 0 ) == 0 && SafeDial.OpenAnim( 2 ) == 1 && SafeDial.OpenAnim( 2.5f ) == 1 && SafeDial.OpenAnim( 1 ) is > 0 and < 1;
	Console.WriteLine( $"right code opens: {opened}, wrong code resets: {reset}, random {random} opens: {rolled}, openAnim curve: {anim}" );
	Console.WriteLine( opened && reset && rolled && anim ? "safe ok" : "safe FAILED" );
	if ( rest.Length > 1 )
	{
		var w = new WorldReader( pak, new UnrealPackage( pak, rest[1] ) ).Read();
		foreach ( var p in w.Props.Values.Where( p => p.Class.StartsWith( "prop_safe" ) ) )
			Console.WriteLine( p.Password is null ? $"  {p.Class} {p.Name} hinge {p.HingeAxis} closed {p.HingeClosed} open {p.HingeOpen} sounds {p.HingeOpenSound} / {p.HingeCloseSound}"
				: $"  {p.Class} {p.Name} locked {p.Locked} password '{p.Password}' objects [{string.Join( ", ", p.Objects )}]" );
	}
	return;
}
if ( command == "propnames" )
{
	// propnames: self-checks that a list_props row with no displayName shows as its class's prop (a poisoned MRE reads "MRE")
	var names = VotvCatalog.Load( pak ).Props;
	foreach ( var id in new[] { "mre", "mre_poison_0", "mre_poison_2", "mre_infested_0" } ) Console.WriteLine( $"{id}: {names[id].DisplayName}" );
	Console.WriteLine( names["mre_poison_0"].DisplayName == names["mre"].DisplayName ? "propnames ok" : "propnames FAILED" );
	Console.WriteLine( $"{names.Values.Count( p => string.IsNullOrWhiteSpace( p.DisplayName ) )} of {names.Count} rows still have no display name" );
	return;
}
if ( command == "grabrules" )
{
	// grabrules [map]: self-checks ActorRules.PropRules (VotV's grab / drag / hand / stash rule, docs/grab-and-drives.md) on
	// known list_props rows, then counts the map's placed props by category under the old port rule and the VotV rule.
	var props = VotvCatalog.Load( pak ).Props;
	string Cat( (bool Grab, bool Drag, bool Hold, bool Collect) r ) =>
		(!r.Grab ? "static" : r.Drag ? "drag" : "carry") + (r.Hold ? "+hold" : "") + (r.Collect ? "+stash" : "");
	(bool, bool, bool, bool) Rule( VotvCatalog.Prop p, bool isStatic ) => ActorRules.PropRules( isStatic, p.Heavy, p.CanHold, p.CanCollect );
	var bad = 0;
	foreach ( var (id, want) in new[] { ("drive", "carry+hold+stash"), ("safe_0", "drag"), ("suitcase", "carry+hold+stash"),
		("garbContainer", "drag"), ("barrel", "drag"), ("mre", "carry+hold+stash"), ("crate", "carry+stash") } )
	{
		var got = Cat( Rule( props[id], false ) );
		if ( got != want ) bad++;
		Console.WriteLine( $"  {(got == want ? "ok " : "BAD")} {id}: heavy {props[id].Heavy} canHold {props[id].CanHold} canCollect {props[id].CanCollect} -> {got} (want {want})" );
	}
	if ( Cat( Rule( props["mre"], true ) ) != "static" ) bad++;
	Console.WriteLine( bad == 0 ? "grabrules ok" : $"grabrules FAILED: {bad} wrong" );
	if ( bad > 0 ) Environment.ExitCode = 1;
	var w = new WorldReader( pak, new UnrealPackage( pak, rest.Length > 1 ? rest[1] : "VotV/Content/maps/untitled_1" ) ).Read();
	// The old port rule: a body only for an unpinned placement that simulates; heavy_ or about 40 kg VotV mass drags (mass
	// estimated as VotvMap.Describe's meta.Weight × massMultiply); hand and stash both needed canHold_, canCollect_ and not heavy.
	var sizes = new Dictionary<string, float>();
	float Kg( WorldData.Placement m )
	{
		if ( m.MassKg > 0 ) return MathF.Min( m.MassKg, 35 );
		if ( !sizes.TryGetValue( m.Mesh, out var v ) )
		{
			v = 1000;
			try
			{
				var mesh = StaticMeshReader.Read( new UnrealPackage( pak, WaterBuoyancy.PakPath( m.Mesh ) ) );
				var (lo, hi) = (new float[] { 1e9f, 1e9f, 1e9f }, new float[] { -1e9f, -1e9f, -1e9f });
				for ( var i = 0; i < mesh.VertexCount * 3; i++ ) { lo[i % 3] = MathF.Min( lo[i % 3], mesh.Positions[i] ); hi[i % 3] = MathF.Max( hi[i % 3], mesh.Positions[i] ); }
				v = (hi[0] - lo[0]) * (hi[1] - lo[1]) * (hi[2] - lo[2]);
			}
			catch { }
			sizes[m.Mesh] = v;
		}
		var t = m.Transforms[0];
		var scale = MathF.Sqrt( t.M00 * t.M00 + t.M01 * t.M01 + t.M02 * t.M02 ) * MathF.Sqrt( t.M10 * t.M10 + t.M11 * t.M11 + t.M12 * t.M12 ) * MathF.Sqrt( t.M20 * t.M20 + t.M21 * t.M21 + t.M22 * t.M22 );
		return MathF.Min( 35, MathF.Max( .1f, MathF.Pow( v * scale * .75f * .001f, .75f ) ) );
	}
	var meshes = w.Meshes.Where( m => m.Owner != null && m.Transforms.Count == 1 ).GroupBy( m => m.Owner ).ToDictionary( g => g.Key, g => g.ToList() );
	var moves = new Dictionary<string, int>();
	var examples = new Dictionary<string, SortedSet<string>>();
	var (rows, frozen, statics) = (0, 0, 0);
	foreach ( var p in w.Props.Values )
	{
		if ( p.PropId is null || !props.TryGetValue( p.PropId, out var row ) || !meshes.TryGetValue( p.Name, out var parts ) ) continue;
		rows++;
		if ( p.Static ) statics++;
		if ( p.Frozen && !p.Static ) frozen++;
		var body = parts.FirstOrDefault( m => m.SimulatePhysics );
		var heavyOld = row.Heavy || (body is not null && Kg( body ) * row.MassMultiply >= 40);
		var keepOld = body is not null && p.CanCollect && !row.Heavy && row.CanHold;
		var old = Cat( (body is not null, body is not null && heavyOld, keepOld, keepOld) );
		var now = Cat( Rule( row, p.Static ) );
		var key = old == now ? "unchanged" : $"{old} -> {now}";
		moves[key] = moves.GetValueOrDefault( key ) + 1;
		if ( !examples.TryGetValue( key, out var ids ) ) examples[key] = ids = new();
		ids.Add( p.PropId );
	}
	Console.WriteLine( $"{w.Props.Count} placed props, {rows} with a list_props row and a mesh: {statics} static, {frozen} frozen or stuck" );
	var drives = w.Props.Values.Where( p => p.Class.StartsWith( "prop_drive", StringComparison.OrdinalIgnoreCase ) ).ToList();
	Console.WriteLine( $"  drives: {drives.Count} placed ({string.Join( ", ", drives.Select( d => d.PropId ).Distinct() )}), {drives.Count( d => meshes.TryGetValue( d.Name, out var m ) && m.Any( x => x.SimulatePhysics ) )} simulating, {drives.Count( d => d.Static || d.Frozen )} static or frozen" );
	Console.WriteLine( "  frozen or stuck classes: " + string.Join( ", ", w.Props.Values.Where( p => p.Frozen && !p.Static ).GroupBy( p => p.Class ).Select( g => $"{g.Key} {g.Count()}" ) ) );
	foreach ( var (key, n) in moves.OrderByDescending( kv => kv.Value ) ) Console.WriteLine( $"  {n,5}  {key}{(key == "unchanged" ? "" : $"  e.g. {string.Join( ", ", examples[key].Take( 6 ) )}")}" );
	return;
}
if ( command == "pots" )
{
	// pots <map>: placed empty pots' @dirtLevel (VotvFarmPot's start); self-checks it against the dirt mesh the level saved (compostLayer_N, none at 0)
	var w = new WorldReader( pak, new UnrealPackage( pak, rest[1] ) ).Read();
	var bad = 0;
	foreach ( var p in w.Props.Values.Where( p => p.Class.StartsWith( "prop_emptyFillablePot" ) ) )
	{
		var dirt = w.Meshes.FirstOrDefault( m => m.Owner == p.Name && m.Component == "dirt" )?.Mesh;
		var ok = p.DirtLevel == 0 ? dirt is null : dirt?.EndsWith( $"compostLayer_{Math.Clamp( p.DirtLevel, 1, 5 )}" ) == true;
		if ( !ok ) bad++;
		Console.WriteLine( $"  {(ok ? "ok " : "BAD")} {p.Class} {p.Name} dirtLevel {p.DirtLevel} dirt {dirt ?? "none"}" );
	}
	Console.WriteLine( bad == 0 ? "pots ok" : $"pots: {bad} mismatched" );
	return;
}
if ( command == "buoyancy" )
{
	// buoyancy [filter]: physical material of each list_props mesh's material slot 0 and its lib.getBoyoancy value (docs/water.md)
	var props = VotvCatalog.Load( pak ).Props;
	(string Phys, float B) Of( string mesh )
	{
		var path = WaterBuoyancy.PakPath( mesh );
		if ( path is null || !pak.Exists( path + ".uasset" ) ) return (null, float.NaN);
		var slot = StaticMeshReader.Read( new UnrealPackage( pak, path ) ).Materials.FirstOrDefault( m => m.MaterialIndex == 0 );
		var phys = WaterBuoyancy.PhysicalMaterial( pak, WaterBuoyancy.PakPath( slot?.MaterialPackage ) );
		return (phys, WaterBuoyancy.Of( phys ));
	}
	foreach ( var p in props.Values.Where( p => rest.Length > 1 && $"{p.Id} {p.Class} {p.Mesh}".Contains( rest[1], StringComparison.OrdinalIgnoreCase ) ) )
	{
		var (phys, b) = Of( p.Mesh );
		Console.WriteLine( $"  {p.Id} {p.Class} {p.Mesh}: {phys ?? "default"} b {b}" );
	}
	// Self-check: the safe sinks (metal, not in the table); crate, plastic bottle, gas can and soccer ball float
	var bad = 0;
	foreach ( var (id, expected) in new[] { ("safe_0", 0f), ("crate", 1.2f), ("g_bottle_0", 1f), ("gascan", 2f), ("fireball", 3f) } )
	{
		var (phys, b) = Of( props[id].Mesh );
		if ( b != expected ) bad++;
		Console.WriteLine( $"  {(b == expected ? "ok " : "BAD")} {id} {props[id].Mesh}: {phys ?? "default"} b {b} (want {expected})" );
	}
	Console.WriteLine( bad == 0 ? "buoyancy ok" : $"buoyancy FAILED: {bad} wrong" );
	if ( bad > 0 ) Environment.ExitCode = 1;
	return;
}
if ( command == "physsounds" )
{
	// physsounds [filter]: list_physSound row of each list_props mesh's slot-0 physical material, as VotvModel.PhysSound
	// resolves it (docs/physics-sounds.md); self-checks a few known items
	var catalog = VotvCatalog.Load( pak );
	(string Phys, VotvCatalog.PhysSound Row) Of( string mesh )
	{
		var path = WaterBuoyancy.PakPath( mesh );
		if ( path is null || !pak.Exists( path + ".uasset" ) ) return (null, VotvCatalog.DefaultPhysSound);
		var phys = WaterBuoyancy.PhysicalMaterial( pak, WaterBuoyancy.PakPath( WaterBuoyancy.SlotZero( StaticMeshReader.Read( new UnrealPackage( pak, path ) ) ) ) );
		return (phys, phys is not null && catalog.PhysSounds.TryGetValue( phys, out var row ) ? row : VotvCatalog.DefaultPhysSound);
	}
	string Line( VotvCatalog.Prop p )
	{
		var (phys, row) = Of( p.Mesh );
		return $"{p.Id} {p.Mesh}: {phys ?? "none"}{(row == VotvCatalog.DefaultPhysSound ? " (default row)" : "")} impact {row.Impact ?? "-"} soft {row.Soft ?? "-"} scrape {row.Scrape ?? "-"}";
	}
	Console.WriteLine( $"{catalog.PhysSounds.Count} list_physSound rows" );
	foreach ( var p in catalog.Props.Values.Where( p => rest.Length > 1 && $"{p.Id} {p.Class} {p.Mesh}".Contains( rest[1], StringComparison.OrdinalIgnoreCase ) ) )
		Console.WriteLine( "  " + Line( p ) );
	// Self-check: the metal trash can (garbageBin2) must be a metal row; none of these may fall back to the default (silent) row
	var bad = 0;
	foreach ( var (id, metal) in new[] { ("garbBin2", true), ("wastebasket", false), ("safe_0", false), ("crate", false), ("cbox_222", false), ("beer_0", false) } )
	{
		var (phys, row) = Of( catalog.Props[id].Mesh );
		var ok = row != VotvCatalog.DefaultPhysSound && row.Impact is not null && (!metal || phys.StartsWith( "metal", StringComparison.OrdinalIgnoreCase ));
		if ( !ok ) bad++;
		Console.WriteLine( $"  {(ok ? "ok " : "BAD")} {Line( catalog.Props[id] )}" );
	}
	var assets = catalog.PhysSounds.Values.SelectMany( r => new[] { r.Step, r.Impact, r.Soft, r.Damaged, r.Destroyed, r.Scrape } ).Where( s => s is not null ).Distinct().ToList();
	var missing = assets.Where( s => !s.StartsWith( "/Game/audio/" ) || !pak.Exists( WaterBuoyancy.PakPath( s ) + ".uasset" ) ).ToList();
	foreach ( var s in missing ) Console.WriteLine( $"  BAD sound outside /Game/audio or missing: {s}" );
	Console.WriteLine( bad == 0 && missing.Count == 0 ? $"physsounds ok ({assets.Count} sounds)" : $"physsounds FAILED: {bad} wrong items, {missing.Count} bad sounds" );
	if ( bad > 0 || missing.Count > 0 ) Environment.ExitCode = 1;
	return;
}
if ( command == "grepnames" )
{
	foreach ( var file in pak.Files.Keys.Where( k => k.EndsWith( ".umap" ) || (rest.Length > 2 && k.EndsWith( ".uasset" )) ) )
	{
		try
		{
			var pkg = new UnrealPackage( pak, file[..file.LastIndexOf( '.' )], headerOnly: true );
			var hits = pkg.Names.Where( n => n.Contains( rest[1], StringComparison.OrdinalIgnoreCase ) ).ToList();
			if ( hits.Count > 0 ) Console.WriteLine( $"{file}: {string.Join( ", ", hits.Take( 8 ) )}" );
		}
		catch { }
	}
	return;
}
if ( command == "classes" )
{
	var pkg = new UnrealPackage( pak, rest[1], headerOnly: true );
	Console.WriteLine( $"exports {pkg.Exports.Count}, imports {pkg.Imports.Count}" );
	foreach ( var g in pkg.Exports.GroupBy( e => e.ClassName ).OrderByDescending( g => g.Count() ).Take( 60 ) ) Console.WriteLine( $"  {g.Count(),6} {g.Key}" );
	return;
}
if ( command == "allclasses" )
{
	// allclasses <package> [regex]: every export class (optionally filtered), with counts
	var pkg = new UnrealPackage( pak, rest[1], headerOnly: true );
	var filter = rest.Length > 2 ? new System.Text.RegularExpressions.Regex( rest[2], System.Text.RegularExpressions.RegexOptions.IgnoreCase ) : null;
	foreach ( var g in pkg.Exports.GroupBy( e => e.ClassName ).Where( g => filter is null || filter.IsMatch( g.Key ) ).OrderByDescending( g => g.Count() ) ) Console.WriteLine( $"  {g.Count(),6} {g.Key}" );
	return;
}
if ( command == "actorsof" )
{
	// actorsof <package> <class regex>: placed actors of matching classes with their world position (UE cm) and own properties
	var pkg = new UnrealPackage( pak, rest[1] );
	var wr = new WorldReader( pak, pkg );
	var filter = new System.Text.RegularExpressions.Regex( rest[2], System.Text.RegularExpressions.RegexOptions.IgnoreCase );
	for ( var i = 1; i <= pkg.Exports.Count; i++ )
	{
		var e = pkg.Exports[i - 1];
		if ( !filter.IsMatch( e.ClassName ) || pkg.ClassName( e.OuterIndex ) != "Level" ) continue;
		var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
		var root = props.Get<ObjectRef>( "RootComponent" ).Index;
		var t = root > 0 ? wr.WorldTransform( root ) : UMatrix.Identity;
		Console.WriteLine( $"#{i} {e.ClassName} {e.ObjectName} at {t.TX:F0},{t.TY:F0},{t.TZ:F0}" );
		Print( props, "    " );
	}
	return;
}
if ( command == "exports" )
{
	// exports <package> <class> [count] [skip]
	var pkg = new UnrealPackage( pak, rest[1] );
	var count = rest.Length > 3 ? int.Parse( rest[3] ) : 3;
	var skip = rest.Length > 4 ? int.Parse( rest[4] ) : 0;
	foreach ( var e in pkg.Exports.Where( e => e.ClassName == rest[2] ).Skip( skip ).Take( count ) )
	{
		var idx = pkg.Exports.IndexOf( e ) + 1;
		Console.WriteLine( $"export #{idx} {e.ClassName} {e.ObjectName} outer {pkg.ObjectName( e.OuterIndex )} template {e.TemplateIndex}:{pkg.ObjectName( e.TemplateIndex )} ({pkg.ClassName( e.TemplateIndex )}) size {e.SerialSize}" );
		var r = pkg.ExportReader( e );
		try { Print( PropertyReader.ReadTagged( pkg, r ), "    " ); } catch ( Exception ex ) { Console.WriteLine( "    !! " + ex.Message ); }
		Console.WriteLine( $"    -- {r.Length - r.Position} native bytes" );
	}
	return;
}
if ( command == "texfilters" )
{
	var stats = new Dictionary<string, int>();
	foreach ( var file in pak.Files.Keys.Where( k => k.StartsWith( "VotV/Content/meshes" ) && k.EndsWith( ".uasset" ) ) )
	{
		try
		{
			var pkg = new UnrealPackage( pak, file[..^7] );
			var e = pkg.FindExport( "Texture2D" ); if ( e is null ) continue;
			var p = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
			var key = $"Filter={p.Get<string>( "Filter" ) ?? "default"} LODGroup={p.Get<string>( "LODGroup" ) ?? "default"}";
			stats[key] = stats.GetValueOrDefault( key ) + 1;
		}
		catch { }
	}
	foreach ( var (k, v) in stats.OrderByDescending( x => x.Value ) ) Console.WriteLine( $"{v,6} {k}" );
	return;
}
if ( command == "import" )
{
	var pkg = new UnrealPackage( pak, rest[1], headerOnly: true );
	foreach ( var s in rest.Skip( 2 ) ) { var i = int.Parse( s ); Console.WriteLine( $"{i}: {pkg.ClassName( i )} {pkg.ObjectName( i )} in {pkg.ImportPackagePath( i )}" ); }
	return;
}
if ( command == "world" )
{
	var sw = System.Diagnostics.Stopwatch.StartNew();
	var pkg = new UnrealPackage( pak, rest[1] );
	var loadTime = sw.Elapsed.TotalSeconds;
	var wr = new WorldReader( pak, pkg );
	var w = wr.Read();
	Console.WriteLine( $"load {loadTime:F1}s, read {sw.Elapsed.TotalSeconds - loadTime:F1}s" );
	Console.WriteLine( $"mesh placements {w.Meshes.Count}, instances {w.Meshes.Sum( m => m.Transforms.Count )}, unique meshes {w.Meshes.Select( m => m.Mesh ).Distinct().Count()}" );
	Console.WriteLine( $"landscape components {w.LandscapeComponents.Count}" );
	foreach ( var a in w.Actors ) Console.WriteLine( $"actor {a.Class} {a.Name} at {a.Transform.TX:F0},{a.Transform.TY:F0},{a.Transform.TZ:F0}" );
	foreach ( var g in w.Meshes.Where( m => m.Transforms.Count > 1 ).OrderByDescending( m => m.Transforms.Count ).Take( 8 ) ) Console.WriteLine( $"  instanced {g.Transforms.Count} x {g.Mesh}" );
	foreach ( var warn in wr.Warnings.Take( 15 ) ) Console.WriteLine( "WARN " + warn );
	var xs = w.Meshes.SelectMany( m => m.Transforms ).ToList();
	Console.WriteLine( $"x {xs.Min( t => t.TX ):F0}..{xs.Max( t => t.TX ):F0} y {xs.Min( t => t.TY ):F0}..{xs.Max( t => t.TY ):F0} z {xs.Min( t => t.TZ ):F0}..{xs.Max( t => t.TZ ):F0}" );
	return;
}
if ( command == "terrain" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	var cache = new Dictionary<int, TextureData>();
	float qx = float.Parse( rest[2] ), qy = float.Parse( rest[3] );
	float minZ = float.MaxValue, maxZ = float.MinValue; var formats = new HashSet<string>();
	foreach ( var c in w.LandscapeComponents )
	{
		var g = LandscapeReader.Read( pkg, c, cache );
		formats.Add( cache[c.HeightmapIndex].Format );
		var t = c.Transform;
		for ( var i = 0; i < g.Heights.Length; i++ )
		{
			float lx = i % g.Size, ly = i / g.Size, lz = g.Heights[i];
			var wz = lx * t.M02 + ly * t.M12 + lz * t.M22 + t.TZ;
			minZ = Math.Min( minZ, wz ); maxZ = Math.Max( maxZ, wz );
		}
		// world xy of the component's corners
		float x0 = t.TX, y0 = t.TY, x1 = t.TX + c.ComponentSizeQuads * t.M00, y1 = t.TY + c.ComponentSizeQuads * t.M11;
		if ( qx >= Math.Min( x0, x1 ) && qx <= Math.Max( x0, x1 ) && qy >= Math.Min( y0, y1 ) && qy <= Math.Max( y0, y1 ) )
		{
			int lx = (int)((qx - t.TX) / t.M00), ly = (int)((qy - t.TY) / t.M11);
			var h = g.Heights[ly * g.Size + lx];
			Console.WriteLine( $"query in component at {t.TX},{t.TY} scale {t.M00},{t.M11},{t.M22}: ground z {h * t.M22 + t.TZ:F0}" );
		}
	}
	Console.WriteLine( $"terrain z {minZ:F0}..{maxZ:F0}, heightmap formats {string.Join( ",", formats )}" );
	return;
}
if ( command == "named" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var target = pkg.Exports.FindIndex( e => e.ObjectName == rest[2] ) + 1;
	foreach ( var (e, i) in pkg.Exports.Select( ( e, i ) => (e: e, i: i + 1) ).Where( x => x.i == target || x.e.OuterIndex == target ) )
	{
		Console.WriteLine( $"#{i} {e.ClassName} {e.ObjectName} template {pkg.ObjectName( e.TemplateIndex )} in {pkg.ImportPackagePath( e.TemplateIndex )}" );
		Print( PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) ), "    " );
	}
	return;
}
if ( command == "collision" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	Console.WriteLine( $"placements {w.Meshes.Count}, colliding {w.Meshes.Count( m => m.Collision )}, instances {w.Meshes.Sum( m => m.Transforms.Count )}" );
	foreach ( var m in w.Meshes.Where( m => m.Owner?.StartsWith( "caveSegment" ) == true ) ) Console.WriteLine( $"  {m.Owner} {m.Mesh} collide {m.Collision}" );
	foreach ( var g in w.Meshes.GroupBy( m => m.Collision ).Select( g => (g.Key, string.Join( ", ", g.Select( m => m.Mesh.Split( '/' ).Last() ).Distinct().Take( 12 ) )) ) ) Console.WriteLine( $"  collide={g.Key}: {g.Item2}" );
	return;
}
if ( command == "landmat" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	foreach ( var c in w.LandscapeComponents.Take( 3 ) ) Console.WriteLine( $"material {c.Material ?? "(null)"}" );
	var e = pkg.Exports.First( x => x.ClassName == "LandscapeComponent" );
	var p = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
	foreach ( var k in p.Keys.Where( k => k.Contains( "Material" ) ) ) Console.WriteLine( $"  {k}: {p[k]}" );
	return;
}
if ( command == "layers" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var counts = new Dictionary<string, int>();
	foreach ( var e in pkg.Exports.Where( x => x.ClassName == "LandscapeComponent" ) )
	{
		var p = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
		foreach ( var a in p.Array( "WeightmapLayerAllocations" ).OfType<PropertyBag>() )
		{
			var li = a.Get<ObjectRef>( "LayerInfo" ).Index;
			var name = li < 0 ? pkg.ObjectName( li ) : li > 0 ? "export:" + pkg.ObjectName( li ) : "null";
			counts[name] = counts.GetValueOrDefault( name ) + 1;
		}
	}
	foreach ( var (k, v) in counts ) Console.WriteLine( $"{v,4} {k}" );
	return;
}
if ( command == "holes" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	var cache = new Dictionary<int, TextureData>();
	float ex = float.Parse( rest[2] ), ey = float.Parse( rest[3] );
	foreach ( var c in w.LandscapeComponents.Where( c => c.Layers.Any( l => l.Layer == "DataLayer" ) ) )
	{
		var g = LandscapeReader.Read( pkg, c, cache );
		var t = c.Transform;
		var holeVerts = Enumerable.Range( 0, g.Size * g.Size ).Where( i => g.Holes?[i] == true ).ToList();
		if ( holeVerts.Count == 0 ) { Console.WriteLine( $"component at {t.TX},{t.TY}: no holes" ); continue; }
		var pts = holeVerts.Select( i => (x: (i % g.Size) * t.M00 + t.TX, y: (i / g.Size) * t.M11 + t.TY, z: g.Heights[i] * t.M22 + t.TZ) ).ToList();
		var nearest = pts.OrderBy( p => (p.x - ex) * (p.x - ex) + (p.y - ey) * (p.y - ey) ).First();
		Console.WriteLine( $"component at {t.TX},{t.TY}: {holeVerts.Count} hole verts, nearest to query {nearest.x:F0},{nearest.y:F0},{nearest.z:F0} dist {MathF.Sqrt( (nearest.x - ex) * (nearest.x - ex) + (nearest.y - ey) * (nearest.y - ey) ):F0}" );
	}
	return;
}
if ( command == "near" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var wr = new WorldReader( pak, pkg );
	float qx = float.Parse( rest[2] ), qy = float.Parse( rest[3] ), qz = float.Parse( rest[4] ), r = float.Parse( rest[5] );
	for ( var i = 0; i < pkg.Exports.Count; i++ )
	{
		var e = pkg.Exports[i];
		if ( !e.ClassName.EndsWith( "Component" ) ) continue;
		UMatrix m;
		try { m = wr.WorldTransform( i + 1 ); } catch { continue; }
		var d = MathF.Sqrt( (m.TX - qx) * (m.TX - qx) + (m.TY - qy) * (m.TY - qy) + (m.TZ - qz) * (m.TZ - qz) );
		if ( d > r ) continue;
		string extra = "";
		try { var p = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) ); var sm = p.Get<ObjectRef>( "StaticMesh" ); if ( !sm.IsNull ) extra = " mesh " + pkg.ObjectName( sm.Index ); var ca = p.Get<ObjectRef>( "ChildActorClass" ); if ( !ca.IsNull ) extra += " childclass " + pkg.ObjectName( ca.Index ); } catch { }
		Console.WriteLine( $"{d,6:F0} {e.ClassName} {e.ObjectName} of {pkg.ObjectName( e.OuterIndex )} at {m.TX:F0},{m.TY:F0},{m.TZ:F0} tmpl {pkg.ObjectName( e.TemplateIndex )}{extra}" );
	}
	return;
}
if ( command == "actors" )
{
	// actors <package> [x y z radius] : level actors (exports outered to PersistentLevel) with their root location
	var pkg = new UnrealPackage( pak, rest[1] );
	var wr = new WorldReader( pak, pkg );
	var level = pkg.Exports.FindIndex( e => e.ClassName == "Level" ) + 1;
	var near = rest.Length > 5;
	float qx = near ? float.Parse( rest[2] ) : 0, qy = near ? float.Parse( rest[3] ) : 0, qz = near ? float.Parse( rest[4] ) : 0, r = near ? float.Parse( rest[5] ) : 0;
	for ( var i = 0; i < pkg.Exports.Count; i++ )
	{
		var e = pkg.Exports[i];
		if ( e.OuterIndex != level ) continue;
		UMatrix m = UMatrix.Identity;
		try { var root = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) ).Get<ObjectRef>( "RootComponent" ).Index; if ( root > 0 ) m = wr.WorldTransform( root ); } catch { }
		var d = MathF.Sqrt( (m.TX - qx) * (m.TX - qx) + (m.TY - qy) * (m.TY - qy) + (m.TZ - qz) * (m.TZ - qz) );
		if ( near && d > r ) continue;
		Console.WriteLine( $"{(near ? $"{d,6:F0} " : "")}{e.ClassName} {e.ObjectName} at {m.TX:F0},{m.TY:F0},{m.TZ:F0}" );
	}
	return;
}
if ( command == "swingers" )
{
	// swingers <package>: every prop_swinger placement with its hinge inputs and the swing the port computed before/after
	// docs/swinger-doors.md. Angles are about the Unreal local axis (MakeRotator roll/pitch/yaw), relative to the placed pose.
	var pkg = new UnrealPackage( pak, rest[1] );
	var wr = new WorldReader( pak, pkg );
	var w = wr.Read();
	static float[] Rot( string axis, float deg ) => axis switch { "X" => new[] { 0, 0, deg }, "Y" => new[] { deg, 0, 0 }, _ => new[] { 0, deg, 0f } };
	static string V( float x, float y, float z ) => $"({x,6:F1},{y,6:F1},{z,6:F1})";
	Console.WriteLine( "name | class | axis vert back lock opened | L off rotAx force | pivot(UE cm, mesh) | world pos | world axis | CAC rel rot | latchOK" );
	Console.WriteLine( "   before: angle range (UE deg) & centre motion  ||  after: closed -> open & centre motion (UE world cm)" );
	foreach ( var p in w.Props.Values.Where( p => p.HingeAxis is not null ).OrderBy( p => p.Name ) )
	{
		var actor = pkg.Exports.FindIndex( e => e.ObjectName == p.Name ) + 1;
		var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[actor - 1] ) );
		var root = props.Get<ObjectRef>( "RootComponent" ).Index;
		var m = root > 0 ? wr.WorldTransform( root ) : UMatrix.Identity;
		var cac = props.Get<ObjectRef>( "ParentComponent" ).Index;
		var rel = "-";
		if ( cac > 0 )
		{
			var parent = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[cac - 1] ) ).Get<ObjectRef>( "AttachParent" ).Index;
			var pm = parent > 0 ? wr.WorldTransform( parent ) : UMatrix.Identity;
			// door axes expressed in the attach parent's axes (rows), to spot yawed/rolled child actors
			float D( float ax, float ay, float az, float bx, float by, float bz ) => (ax * bx + ay * by + az * bz) / MathF.Sqrt( (bx * bx + by * by + bz * bz) * (ax * ax + ay * ay + az * az) );
			var yaw = MathF.Atan2( D( m.M00, m.M01, m.M02, pm.M10, pm.M11, pm.M12 ), D( m.M00, m.M01, m.M02, pm.M00, pm.M01, pm.M02 ) ) * 180 / MathF.PI;
			var up = D( m.M20, m.M21, m.M22, pm.M20, pm.M21, pm.M22 );
			rel = $"yaw {yaw:F0} upDot {up:F2} on {pkg.ObjectName( parent )}";
		}
		var l = p.HingeLocation;
		// Test point: the door mesh's bounds centre (local UE cm); the origin often is the hinge itself
		var c = new float[3];
		if ( w.Meshes.FirstOrDefault( x => x.Owner == p.Name ) is { } placement )
		{
			var sm = StaticMeshReader.Read( new UnrealPackage( pak, placement.Mesh.TrimStart( '/' ).Replace( "Game/", "VotV/Content/" ) ) );
			for ( var k = 0; k < 3; k++ )
			{
				float lo = float.MaxValue, hi = float.MinValue;
				for ( var i = 0; i < sm.VertexCount; i++ ) { lo = Math.Min( lo, sm.Positions[i * 3 + k] ); hi = Math.Max( hi, sm.Positions[i * 3 + k] ); }
				c[k] = (lo + hi) / 2;
			}
		}
		// Motion of the mesh centre about the pivot for a local rotation of deg about the hinge axis, in UE world cm
		(float x, float y, float z) Moved( float deg )
		{
			var r = UMatrix.FromTRS( new float[3], Rot( p.HingeAxis, deg ), new[] { 1f, 1, 1 } );
			float ox = c[0] - l[0], oy = c[1] - l[1], oz = c[2] - l[2];
			float lx = ox * r.M00 + oy * r.M10 + oz * r.M20 + l[0] - 0, ly = ox * r.M01 + oy * r.M11 + oz * r.M21 + l[1], lz = ox * r.M02 + oy * r.M12 + oz * r.M22 + l[2];
			return (lx * m.M00 + ly * m.M10 + lz * m.M20, lx * m.M01 + ly * m.M11 + lz * m.M21, lx * m.M02 + ly * m.M12 + lz * m.M22);
		}
		string Swing( float from, float to ) { var (a, b) = (Moved( from ), Moved( to )); return $"{from,6:F0} -> {to,6:F0} moves {V( b.x - a.x, b.y - a.y, b.z - a.z )}"; }
		var (ax, ay, az) = p.HingeAxis switch { "X" => (m.M00, m.M01, m.M02), "Y" => (m.M10, m.M11, m.M12), _ => (m.M20, m.M21, m.M22) };
		var len = MathF.Sqrt( ax * ax + ay * ay + az * az );
		// Old port: s&box FromAxis(X→Forward, Y→Right, Z→Up, clamp(L)·sign(force)) is UE roll/pitch +θ, yaw −θ
		var oldAngle = Math.Clamp( p.HingeLimit, 10, 150 ) * (p.HingeForce < 0 ? -1 : 1) * (p.HingeAxis == "Z" ? -1 : 1);
		var before = p.HingeOpened ? Swing( oldAngle, 0 ) + " (placed open: closes back by it)" : Swing( 0, oldAngle );
		// Lockable latch (tick): forward-arrow vs mirrorAxis vectors meet at θ = rotateAxis − 2L + offset (Z); X/Y meet at the placed pose
		var latch = p.HingeAxis == "Z" ? p.HingeRotateAxis - 2 * p.HingeLimit + p.HingeOffset : 0;
		var latchOk = !p.HingeLockable ? "n/a" : MathF.Abs( latch - p.HingeClosed ) < 1 ? "yes" : $"NO latch@{latch:F0}";
		Console.WriteLine( $"{p.Name} | {p.Class} | {p.HingeAxis} {(p.HingeVertical ? "V" : "-")} {(p.HingeBackwards ? "B" : "-")} {(p.HingeLockable ? "L" : "-")} {(p.HingeOpened ? "O" : "-")}"
			+ $" | {p.HingeLimit:F0} {p.HingeOffset:F0} {p.HingeRotateAxis:F0} {p.HingeForce:F0} | {V( l[0], l[1], l[2] )} | {V( m.TX, m.TY, m.TZ )} | {V( ax / len, ay / len, az / len )} | {rel} | {latchOk}" );
		Console.WriteLine( $"   centre {V( c[0], c[1], c[2] )} mesh-local; before: {before}  ||  after: {Swing( p.HingeClosed, p.HingeOpen )}{(p.HingeClosed != 0 ? $" (placed {-p.HingeClosed:+0;-0} from closed)" : "")}; range [{p.HingeMin:F0}, {p.HingeMax:F0}]; sounds {p.HingeOpenSound?.Split( '/' ).Last() ?? "-"} / {p.HingeCloseSound?.Split( '/' ).Last() ?? "-"}" );
	}
	return;
}
if ( command == "placed" )
{
	// placed <package> x y z radius : mesh placements the map loader would spawn near a point, with their owner's class
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	var classes = pkg.Exports.GroupBy( e => e.ObjectName ).ToDictionary( g => g.Key, g => g.First().ClassName );
	float qx = float.Parse( rest[2] ), qy = float.Parse( rest[3] ), qz = float.Parse( rest[4] ), r = float.Parse( rest[5] );
	foreach ( var p in w.Meshes )
		foreach ( var m in p.Transforms )
		{
			var d = MathF.Sqrt( (m.TX - qx) * (m.TX - qx) + (m.TY - qy) * (m.TY - qy) + (m.TZ - qz) * (m.TZ - qz) );
			if ( d > r ) continue;
			Console.WriteLine( $"{d,6:F0} {p.OwnerClass} {p.Owner} root {p.Root} {p.Mesh.Split( '/' ).Last()} at {m.TX:F0},{m.TY:F0},{m.TZ:F0} vis {p.Visible} col {p.Collision} sim {p.SimulatePhysics}" );
		}
	return;
}
if ( command == "bsp" )
{
	// bsp <package> [x y z radius] : the level BSP's faces, per material, with winding vs normal and faces near a point
	var pkg = new UnrealPackage( pak, rest[1] );
	var level = pkg.Exports.FindIndex( e => e.ClassName == "Level" ) + 1;
	var model = pkg.Exports.First( e => e.ClassName == "Model" && e.OuterIndex == level );
	var bsp = BspReader.Read( pkg, model );
	Console.WriteLine( $"sections {bsp.Sections.Count}, collision tris {bsp.CollisionIndices.Count / 3}" );
	foreach ( var s in bsp.Sections )
	{
		int pos = 0, neg = 0;
		for ( var t = 0; t < s.Indices.Count; t += 3 )
		{
			int a = s.Indices[t] * 3, b = s.Indices[t + 1] * 3, c = s.Indices[t + 2] * 3;
			float ax = s.Positions[b] - s.Positions[a], ay = s.Positions[b + 1] - s.Positions[a + 1], az = s.Positions[b + 2] - s.Positions[a + 2];
			float bx = s.Positions[c] - s.Positions[a], by = s.Positions[c + 1] - s.Positions[a + 1], bz = s.Positions[c + 2] - s.Positions[a + 2];
			var d = (ay * bz - az * by) * s.Normals[a] + (az * bx - ax * bz) * s.Normals[a + 1] + (ax * by - ay * bx) * s.Normals[a + 2];
			if ( d > 1e-3f ) pos++; else if ( d < -1e-3f ) neg++;
		}
		float Min( int axis ) { var m = float.MaxValue; for ( var i = axis; i < s.Positions.Count; i += 3 ) m = Math.Min( m, s.Positions[i] ); return m; }
		float Max( int axis ) { var m = float.MinValue; for ( var i = axis; i < s.Positions.Count; i += 3 ) m = Math.Max( m, s.Positions[i] ); return m; }
		Console.WriteLine( $"  {s.Indices.Count / 3,6} tris {s.Material ?? "(default)"} winding +{pos}/-{neg} x {Min( 0 ):F0}..{Max( 0 ):F0} y {Min( 1 ):F0}..{Max( 1 ):F0} z {Min( 2 ):F0}..{Max( 2 ):F0}" );
	}
	if ( rest.Length > 5 )
	{
		float qx = float.Parse( rest[2] ), qy = float.Parse( rest[3] ), qz = float.Parse( rest[4] ), r = float.Parse( rest[5] );
		foreach ( var s in bsp.Sections )
		{
			var near = 0;
			for ( var i = 0; i < s.Positions.Count; i += 3 )
				if ( MathF.Abs( s.Positions[i] - qx ) < r && MathF.Abs( s.Positions[i + 1] - qy ) < r && MathF.Abs( s.Positions[i + 2] - qz ) < r ) near++;
			if ( near > 0 ) Console.WriteLine( $"  near: {near} verts of {s.Material}" );
		}
	}
	return;
}
if ( command == "overlaps" )
{
	// overlaps <package> x y z radius : loose-prop candidates whose bounds overlap another solid placement heavily
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	float qx = float.Parse( rest[2] ), qy = float.Parse( rest[3] ), qz = float.Parse( rest[4] ), r = float.Parse( rest[5] );
	var bounds = new Dictionary<string, (float[] Lo, float[] Hi)>();
	(float[] Lo, float[] Hi)? Local( string mesh )
	{
		if ( bounds.TryGetValue( mesh, out var b ) ) return b;
		try
		{
			var m = StaticMeshReader.Read( new UnrealPackage( pak, mesh.StartsWith( "/Game/" ) ? "VotV/Content/" + mesh[6..] : "Engine/Content/" + mesh[8..] ) );
			var lo = new[] { float.MaxValue, float.MaxValue, float.MaxValue }; var hi = new[] { float.MinValue, float.MinValue, float.MinValue };
			for ( var i = 0; i < m.VertexCount; i++ ) for ( var a = 0; a < 3; a++ ) { lo[a] = Math.Min( lo[a], m.Positions[i * 3 + a] ); hi[a] = Math.Max( hi[a], m.Positions[i * 3 + a] ); }
			return bounds[mesh] = (lo, hi);
		}
		catch { return null; }
	}
	(float[] Lo, float[] Hi)? World( WorldData.Placement p, UMatrix t )
	{
		if ( Local( p.Mesh ) is not { } b ) return null;
		var lo = new[] { float.MaxValue, float.MaxValue, float.MaxValue }; var hi = new[] { float.MinValue, float.MinValue, float.MinValue };
		for ( var c = 0; c < 8; c++ )
		{
			float x = (c & 1) == 0 ? b.Lo[0] : b.Hi[0], y = (c & 2) == 0 ? b.Lo[1] : b.Hi[1], z = (c & 4) == 0 ? b.Lo[2] : b.Hi[2];
			var v = new[] { x * t.M00 + y * t.M10 + z * t.M20 + t.TX, x * t.M01 + y * t.M11 + z * t.M21 + t.TY, x * t.M02 + y * t.M12 + z * t.M22 + t.TZ };
			for ( var a = 0; a < 3; a++ ) { lo[a] = Math.Min( lo[a], v[a] ); hi[a] = Math.Max( hi[a], v[a] ); }
		}
		return (lo, hi);
	}
	bool Near( UMatrix t ) => MathF.Abs( t.TX - qx ) < r && MathF.Abs( t.TY - qy ) < r && MathF.Abs( t.TZ - qz ) < r;
	var solids = w.Meshes.Where( p => p.Collision ).SelectMany( p => p.Transforms.Where( Near ).Select( t => (p, t, b: World( p, t )) ) ).Where( x => x.b is not null ).ToList();
	var reasons = new Dictionary<string, int>();
	foreach ( var a in solids.Where( x => x.p.SimulatePhysics && x.p.Transforms.Count == 1 ) )
	{
		var va = (a.b.Value.Hi[0] - a.b.Value.Lo[0]) * (a.b.Value.Hi[1] - a.b.Value.Lo[1]) * (a.b.Value.Hi[2] - a.b.Value.Lo[2]);
		foreach ( var o in solids )
		{
			if ( ReferenceEquals( o.p, a.p ) || !o.p.SimulatePhysics || o.p.Transforms.Count != 1 ) continue;
			float inter = 1;
			for ( var k = 0; k < 3; k++ ) inter *= Math.Max( 0, Math.Min( a.b.Value.Hi[k], o.b.Value.Hi[k] ) - Math.Max( a.b.Value.Lo[k], o.b.Value.Lo[k] ) );
			var vo = (o.b.Value.Hi[0] - o.b.Value.Lo[0]) * (o.b.Value.Hi[1] - o.b.Value.Lo[1]) * (o.b.Value.Hi[2] - o.b.Value.Lo[2]);
			if ( inter <= 0.5f * Math.Min( va, vo ) || Math.Min( va, vo ) < 1 ) continue;
			var key = $"{a.p.OwnerClass}/{a.p.Mesh.Split( '/' ).Last()} in {o.p.OwnerClass}/{o.p.Mesh.Split( '/' ).Last()} (other sim {o.p.SimulatePhysics}, same root {a.p.Root == o.p.Root})";
			reasons[key] = reasons.GetValueOrDefault( key ) + 1;
		}
	}
	foreach ( var (k, v) in reasons.OrderByDescending( x => x.Value ).Take( 60 ) ) Console.WriteLine( $"{v,4} {k}" );
	return;
}
if ( command == "splines" )
{
	// splines <package> : spline meshes and water volumes; self-checks that each bent mesh starts and ends on its spline
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	Console.WriteLine( $"spline meshes {w.SplineMeshes.Count}, water volumes {w.WaterVolumes.Count}, bsp export {w.BspModel}" );
	var worst = 0f;
	foreach ( var s in w.SplineMeshes )
	{
		var m = StaticMeshReader.Read( new UnrealPackage( pak, "VotV/Content/" + s.Mesh[6..] ) );
		var (pos, _) = SplineMeshDeformer.Deform( m, s );
		foreach ( var (alpha, end) in new[] { (0f, s.StartPos), (1f, s.EndPos) } )
		{
			// vertices at this end of the mesh, averaged, must sit on the spline end (offset 0, symmetric mesh)
			var lo = Enumerable.Range( 0, m.VertexCount ).Select( i => m.Positions[i * 3] ).Min(); var hi = Enumerable.Range( 0, m.VertexCount ).Select( i => m.Positions[i * 3] ).Max();
			var target = alpha == 0 ? lo : hi;
			var ids = Enumerable.Range( 0, m.VertexCount ).Where( i => MathF.Abs( m.Positions[i * 3] - target ) < 0.01f ).ToList();
			float cx = ids.Average( i => pos[i * 3] ), cy = ids.Average( i => pos[i * 3 + 1] ), cz = ids.Average( i => pos[i * 3 + 2] );
			var t = s.Transform;
			float ex = end[0] * t.M00 + end[1] * t.M10 + end[2] * t.M20 + t.TX, ey = end[0] * t.M01 + end[1] * t.M11 + end[2] * t.M21 + t.TY, ez = end[0] * t.M02 + end[1] * t.M12 + end[2] * t.M22 + t.TZ;
			var d = MathF.Sqrt( (cx - ex) * (cx - ex) + (cy - ey) * (cy - ey) + (cz - ez) * (cz - ez) );
			if ( s.ForwardAxis == 0 ) worst = MathF.Max( worst, d );
		}
	}
	Console.WriteLine( $"worst spline end error {worst:F2} cm" );
	foreach ( var g in w.SplineMeshes.GroupBy( s => $"{s.Mesh} on {s.Owner} collide {s.Collision} mat {string.Join( ",", s.Materials )}" ) ) Console.WriteLine( $"  {g.Count(),3} {g.Key}" );
	foreach ( var v in w.WaterVolumes ) Console.WriteLine( $"  water {v.Class} {v.Name} at {v.Box.TX:F0},{v.Box.TY:F0},{v.Box.TZ:F0} extent {v.Extent[0]},{v.Extent[1]},{v.Extent[2]} scale {MathF.Sqrt( v.Box.M00 * v.Box.M00 + v.Box.M01 * v.Box.M01 + v.Box.M02 * v.Box.M02 ):F1},{MathF.Sqrt( v.Box.M10 * v.Box.M10 + v.Box.M11 * v.Box.M11 + v.Box.M12 * v.Box.M12 ):F1},{MathF.Sqrt( v.Box.M20 * v.Box.M20 + v.Box.M21 * v.Box.M21 + v.Box.M22 * v.Box.M22 ):F1}" );
	return;
}
if ( command == "budget" )
{
	// budget <package> : mesh GameObjects the map builder spawns, per object vs with static cells (VotvMap.BuildMeshes)
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	const float Max = 600_000;
	bool In( UMatrix t ) => MathF.Abs( t.TX ) <= Max && MathF.Abs( t.TY ) <= Max && MathF.Abs( t.TZ ) <= Max;
	int Objects( IEnumerable<WorldData.Placement> ps ) => ps.Sum( p => p.Transforms.Count( In ) + (p.Transforms.Count > 1 ? 1 : 0) );
	var all = w.Meshes.Where( p => p.Owner?.Contains( "sky", StringComparison.OrdinalIgnoreCase ) != true ).ToList();
	var cells = CellPlan.Plan( w, 20000, Max );
	var merged = cells.Values.SelectMany( c => c.Select( i => i.Placement ) ).ToHashSet();
	var rest2 = all.Where( p => !merged.Contains( p ) ).ToList();
	Console.WriteLine( $"placements {all.Count}, instances in range {all.Sum( p => p.Transforms.Count( In ) )}" );
	Console.WriteLine( $"per-object build: {Objects( all )} mesh GameObjects" );
	Console.WriteLine( $"with cells: {Objects( rest2 )} mesh GameObjects + {cells.Count} cells = {Objects( rest2 ) + cells.Count}" );
	Console.WriteLine( $"merged instances {cells.Values.Sum( c => c.Count )} (colliding {cells.Values.Sum( c => c.Count( i => i.Placement.Collision ) )}, visible {cells.Values.Sum( c => c.Count( i => i.Placement.Visible ) )}), largest cell {cells.Values.Max( c => c.Count )}" );
	foreach ( var g in rest2.GroupBy( p => p.OwnerClass ).OrderByDescending( g => g.Sum( p => p.Transforms.Count ) ).Take( 12 ) )
		Console.WriteLine( $"  kept per object: {g.Sum( p => p.Transforms.Count ),6} {g.Key}" );
	return;
}
if ( command == "decals" )
{
	var w = new WorldReader( pak, new UnrealPackage( pak, rest[1] ) ).Read();
	Console.WriteLine( $"{w.Decals.Count} decals, {w.Decals.Count( d => MathF.Abs( d.Transform.TX ) > 600000 || MathF.Abs( d.Transform.TY ) > 600000 || MathF.Abs( d.Transform.TZ ) > 600000 )} parked" );
	foreach ( var g in w.Decals.GroupBy( d => d.Material ).OrderByDescending( g => g.Count() ) )
		Console.WriteLine( $"  {g.Count(),4} {g.Key}  e.g. {g.First().OwnerClass} {g.First().Owner}" );
	foreach ( var g in w.Decals.GroupBy( d => d.OwnerClass ).OrderByDescending( g => g.Count() ) ) Console.WriteLine( $"  class {g.Count(),4} {g.Key}" );
	Console.WriteLine( $"sort {w.Decals.Min( d => d.SortOrder )}..{w.Decals.Max( d => d.SortOrder )}; mirrored {w.Decals.Count( d => { var m = d.Transform; return m.M00 * (m.M11 * m.M22 - m.M12 * m.M21) - m.M01 * (m.M10 * m.M22 - m.M12 * m.M20) + m.M02 * (m.M10 * m.M21 - m.M11 * m.M20) < 0; } )}" );
	foreach ( var d in w.Decals.Where( d => rest.Length > 2 && ((d.OwnerClass ?? "") + d.Material).Contains( rest[2], StringComparison.OrdinalIgnoreCase ) ) )
	{
		var m = d.Transform;
		var sx = MathF.Sqrt( m.M00 * m.M00 + m.M01 * m.M01 + m.M02 * m.M02 ); var sy = MathF.Sqrt( m.M10 * m.M10 + m.M11 * m.M11 + m.M12 * m.M12 ); var sz = MathF.Sqrt( m.M20 * m.M20 + m.M21 * m.M21 + m.M22 * m.M22 );
		Console.WriteLine( $"{d.Owner} {d.Material} at {m.TX:F1},{m.TY:F1},{m.TZ:F1} X {m.M00 / sx:F2},{m.M01 / sx:F2},{m.M02 / sx:F2} Y {m.M10 / sy:F2},{m.M11 / sy:F2},{m.M12 / sy:F2} Z {m.M20 / sz:F2},{m.M21 / sz:F2},{m.M22 / sz:F2}" );
		Console.WriteLine( $"    size {string.Join( ",", d.Size )} scale {sx:F3},{sy:F3},{sz:F3} sort {d.SortOrder}; full cm depth {2 * d.Size[0] * sx:F1} width(Z) {2 * d.Size[2] * sz:F1} height(Y) {2 * d.Size[1] * sy:F1}; inches {2 * d.Size[2] * sz / 2.54f:F1} x {2 * d.Size[1] * sy / 2.54f:F1}" );
	}
	return;
}
if ( command == "lights" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	Console.WriteLine( $"{w.Lights.Count} lights" );
	foreach ( var g in w.Lights.GroupBy( l => $"{l.Type} I={l.Intensity:0.###} {(l.InverseSquared ? "invsq" : $"legacy E={l.FalloffExponent}")} R={l.Radius} C={string.Join( ",", l.Color.Select( c => c.ToString( "0.##" ) ) )} cone={l.OuterCone}" ).OrderByDescending( g => g.Count() ) )
		Console.WriteLine( $"  {g.Count(),4} {g.Key} shadows={g.First().Shadows} far={g.Count( l => MathF.Abs( l.Transform.TX ) > 600000 || MathF.Abs( l.Transform.TY ) > 600000 || MathF.Abs( l.Transform.TZ ) > 600000 )}  e.g. {g.First().Owner}" );
	return;
}
if ( command == "physics" )
{
	var pkg = new UnrealPackage( pak, rest[1] );
	var w = new WorldReader( pak, pkg ).Read();
	var sim = w.Meshes.Where( m => m.SimulatePhysics ).ToList();
	Console.WriteLine( $"placements {w.Meshes.Count}, simulate physics {sim.Count} ({sim.Sum( m => m.Transforms.Count )} instances), visible {sim.Count( m => m.Visible )}, colliding {sim.Count( m => m.Collision )}, mass override {sim.Count( m => m.MassKg > 0 )}" );
	// Mirrors VotvMap.IsLooseProp (owner names, 300 cm largest scaled side, single transform, colliding)
	var loose = 0; var looseExcluded = new Dictionary<string, int>();
	foreach ( var g in sim.GroupBy( m => m.Mesh ).OrderByDescending( g => g.Count() ) )
	{
		var size = "?"; var col = "?"; var largest = 0f;
		try
		{
			var mp = new UnrealPackage( pak, "VotV/Content/" + g.Key[6..] );
			var m = StaticMeshReader.Read( mp );
			float Ext( int a ) { var lo = float.MaxValue; var hi = float.MinValue; for ( var i = 0; i < m.VertexCount; i++ ) { lo = Math.Min( lo, m.Positions[i * 3 + a] ); hi = Math.Max( hi, m.Positions[i * 3 + a] ); } return hi - lo; }
			size = $"{Ext( 0 ):F0}x{Ext( 1 ):F0}x{Ext( 2 ):F0}";
			largest = Math.Max( Ext( 0 ), Math.Max( Ext( 1 ), Ext( 2 ) ) );
			if ( m.BodySetupIndex > 0 )
			{
				var body = PropertyReader.ReadTagged( mp, mp.ExportReader( mp.Exports[m.BodySetupIndex - 1] ) );
				var agg = body.Struct( "AggGeom" );
				col = (body.Get<string>( "CollisionTraceFlag" ) ?? "").EndsWith( "UseComplexAsSimple" ) ? "complex"
					: $"cvx{agg?.Array( "ConvexElems" ).Count ?? 0}/box{agg?.Array( "BoxElems" ).Count ?? 0}/sph{agg?.Array( "SphereElems" ).Count ?? 0}/cap{agg?.Array( "SphylElems" ).Count ?? 0}";
			}
			else col = "none";
		}
		catch ( Exception ex ) { col = "err " + ex.Message; }
		var scale = g.First().Transforms[0]; var s0 = MathF.Sqrt( scale.M00 * scale.M00 + scale.M01 * scale.M01 + scale.M02 * scale.M02 );
		Console.WriteLine( $"  {g.Count(),4} {g.Key.Split( '/' ).Last(),-32} {size,-14} scale {s0:0.##} {col} mass {g.First().MassKg} vis {g.First().Visible} e.g. {g.First().Owner}" );
		foreach ( var p in g )
		{
			var t = p.Transforms[0];
			var s = Math.Max( MathF.Sqrt( t.M00 * t.M00 + t.M01 * t.M01 + t.M02 * t.M02 ), Math.Max( MathF.Sqrt( t.M10 * t.M10 + t.M11 * t.M11 + t.M12 * t.M12 ), MathF.Sqrt( t.M20 * t.M20 + t.M21 * t.M21 + t.M22 * t.M22 ) ) );
			var o = (p.Owner ?? "").ToLowerInvariant();
			var reason = p.Transforms.Count != 1 ? "instanced" : !p.Collision ? "no collision" : col == "complex" ? "complex"
				: new[] { "door", "swinger", "curtain", "hanging" }.FirstOrDefault( o.Contains ) is { } n ? n
				: largest * s > 300 ? "large" : null;
			if ( reason is null ) loose++;
			else looseExcluded[reason] = looseExcluded.GetValueOrDefault( reason ) + 1;
		}
	}
	Console.WriteLine( $"loose props {loose}; kept static: {string.Join( ", ", looseExcluded.Select( x => $"{x.Key} {x.Value}" ) )}" );
	return;
}
if ( command == "meshes" )
{
	var ok = 0; var errors = new Dictionary<string, List<string>>();
	var candidates = pak.Files.Keys.Where( k => k.EndsWith( ".uasset" ) ).ToList();
	var sw = System.Diagnostics.Stopwatch.StartNew();
	foreach ( var file in candidates )
	{
		var path = file[..^7];
		UnrealPackage pkg;
		try { pkg = new UnrealPackage( pak, path ); }
		catch ( Exception ex ) { Add( errors, "package: " + ex.Message.Split( ':' ).Last(), path ); continue; }
		if ( pkg.FindExport( "StaticMesh" ) is null ) continue;
		try
		{
			var m = StaticMeshReader.Read( pkg );
			if ( m.VertexCount == 0 || m.Indices.Length == 0 ) Add( errors, "empty", path );
			else ok++;
		}
		catch ( Exception ex ) { Add( errors, ex.GetType().Name + ": " + System.Text.RegularExpressions.Regex.Replace( ex.Message.Replace( path, "" ), @"\d+", "#" ), path ); }
	}
	Console.WriteLine( $"static meshes ok: {ok} in {sw.Elapsed.TotalSeconds:F1}s" );
	foreach ( var (msg, list) in errors.OrderByDescending( x => x.Value.Count ) )
		Console.WriteLine( $"  {list.Count,5} {msg}  e.g. {list[0]}" );
}

static void Add( Dictionary<string, List<string>> d, string k, string v ) { if ( !d.TryGetValue( k, out var l ) ) d[k] = l = new(); l.Add( v ); }

static void Print( PropertyBag bag, string indent )
{
	foreach ( var (k, v) in bag )
	{
		switch ( v )
		{
			case PropertyBag b: Console.WriteLine( $"{indent}{k}: struct {b.StructName}" ); Print( b, indent + "  " ); break;
			case List<object> l:
				Console.WriteLine( $"{indent}{k}: [{l.Count}]" );
				foreach ( var item in l.Take( 6 ) )
					if ( item is PropertyBag ib ) { Console.WriteLine( $"{indent}  - {ib.StructName}" ); Print( ib, indent + "    " ); }
					else Console.WriteLine( $"{indent}  - {Fmt( item )}" );
				break;
			default: Console.WriteLine( $"{indent}{k}: {Fmt( v )}" ); break;
		}
	}
}

static string Fmt( object v ) => v switch
{
	float[] f => string.Join( ", ", f.Select( x => x.ToString( "0.###" ) ) ),
	int[] i => string.Join( ", ", i ),
	null => "(null)",
	_ => v.ToString(),
};



















