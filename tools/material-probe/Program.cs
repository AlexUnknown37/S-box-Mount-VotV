using Votv.Unreal;

// material-probe [pak] [package name fragments to dump]; always prints the full survey.
var pakPath = args.FirstOrDefault( a => a.EndsWith( ".pak", StringComparison.OrdinalIgnoreCase ) )
	?? @"D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Content\Paks\VotV-WindowsNoEditor.pak";
var filters = args.Where( a => a != pakPath ).ToArray();
using var pak = new UnrealPak( File.OpenRead( pakPath ) );
var counts = new Dictionary<(string kind, string name), int>();
int materials = 0, errors = 0;
foreach ( var file in pak.Files.Keys.Where( f => f.StartsWith( "VotV/Content/", StringComparison.OrdinalIgnoreCase ) && f.EndsWith( ".uasset" ) ) )
{
	var path = file[..^7];
	try
	{
		var header = new UnrealPackage( pak, path, headerOnly: true );
		if ( !header.Exports.Any( e => e.ClassName is "Material" or "MaterialInstanceConstant" ) ) continue;
		var pkg = new UnrealPackage( pak, path );
		foreach ( var export in pkg.Exports.Where( e => e.ClassName is "Material" or "MaterialInstanceConstant" ) )
		{
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
			var dump = filters.Any( f => path.Contains( f, StringComparison.OrdinalIgnoreCase ) );
			materials++;
			if ( dump )
			{
				Console.WriteLine( path + " -> " + pkg.ImportPackagePath( props.Get<ObjectRef>( "Parent" ).Index ) );
				Console.WriteLine( "  textures: " + string.Join( ", ", pkg.Imports.Where( i => i.ClassName == "Texture2D" ).Select( i => i.ObjectName ) ) );
				if ( props.Struct( "CachedExpressionData" ) is { } data )
				{
					Console.WriteLine( "  cached: " + string.Join( ", ", data.Keys ) );
					if ( data.Struct( "Parameters" ) is { } defaults )
						Console.WriteLine( "  cached parameters: " + string.Join( ", ", defaults.Keys ) );
				}
			}
			foreach ( var kind in new[] { "Texture", "Vector", "Scalar", "StaticSwitch" } )
			{
				var parameters = kind == "StaticSwitch" ? props.Struct( "StaticParameters" )?.Array( "StaticSwitchParameters" ) : props.Array( kind + "ParameterValues" );
				if ( parameters is null ) continue;
				foreach ( var p in parameters.OfType<PropertyBag>() )
				{
					var name = p.Struct( "ParameterInfo" )?.Get<string>( "Name" ) ?? "(unnamed)";
					var key = (kind, name.ToLowerInvariant());
					counts[key] = counts.GetValueOrDefault( key ) + 1;
					if ( !dump ) continue;
					var value = p.GetValueOrDefault( kind == "StaticSwitch" ? "Value" : "ParameterValue" );
					var display = value switch
					{
						float[] c => string.Join( ", ", c ),
						ObjectRef r => pkg.ImportPackagePath( r.Index ),
						_ => value?.ToString()
					};
					var flag = kind == "StaticSwitch" ? $" (override={p.Get<bool>( "bOverride" )})" : "";
					Console.WriteLine( $"  {kind} {name} = {display}{flag}" );
				}
			}
		}
	}
	catch ( Exception ex )
	{
		errors++;
		Console.Error.WriteLine( $"{path}: {ex.Message}" );
	}
}
Console.WriteLine( $"{materials} material exports, {errors} errors" );
foreach ( var (key, count) in counts.OrderBy( p => p.Key.kind ).ThenByDescending( p => p.Value ) )
	Console.WriteLine( $"{key.kind,-12} {count,5} {key.name}" );
