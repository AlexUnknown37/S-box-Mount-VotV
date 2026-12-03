using Votv.Unreal;

static class AudioInventory
{
	public static void Run( UnrealPak pak, string map )
	{
		var types = new HashSet<string> { "SoundClass", "SoundMix", "SoundAttenuation", "SoundWave", "SoundCue" };
		foreach ( var file in pak.Files.Keys.Where( f => f.EndsWith( ".uasset" ) ).Order() )
		{
			var path = file[..^7];
			var header = new UnrealPackage( pak, path, headerOnly: true );
			if ( !header.Exports.Any( e => types.Contains( e.ClassName ) ) ) continue;
			var pkg = new UnrealPackage( pak, path );
			foreach ( var e in pkg.Exports.Where( e => types.Contains( e.ClassName ) || e.ClassName.StartsWith( "SoundNode" ) ) )
			{
				var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
				var keys = e.ClassName == "SoundWave"
					? new[] { "Volume", "Pitch", "SoundClassObject", "AttenuationSettings", "bLooping", "SoundSubmixObject" }
					: bag.Keys.ToArray();
				Console.WriteLine( $"{path}\t{e.ClassName}\t{e.ObjectName}\t{Fields( pkg, bag, keys )}" );
			}
		}
		var world = new UnrealPackage( pak, map );
		foreach ( var e in world.Exports.Where( e => e.ClassName is "AudioComponent" or "AmbientSound" or "indoorAmbienceVolume_C" or "AudioVolume" ) )
		{
			var bag = PropertyReader.ReadTagged( world, world.ExportReader( e ) );
			Console.WriteLine( $"{map}\t{e.ClassName}\t{world.ObjectName( e.OuterIndex )}/{e.ObjectName}\t{Fields( world, bag, bag.Keys )}" );
		}
	}

	static string Fields( UnrealPackage pkg, PropertyBag bag, IEnumerable<string> keys ) =>
		string.Join( "; ", keys.Where( bag.ContainsKey ).Select( key => $"{key}={Value( pkg, bag[key] )}" ) );

	static string Value( UnrealPackage pkg, object value ) => value switch
	{
		ObjectRef r => pkg.ImportPackagePath( r.Index ) ?? pkg.ObjectName( r.Index ) ?? "None",
		PropertyBag bag => $"{{{Fields( pkg, bag, bag.Keys )}}}",
		System.Collections.IEnumerable items when value is not string => $"[{string.Join( ",", items.Cast<object>().Select( v => Value( pkg, v ) ) )}]",
		_ => Convert.ToString( value, System.Globalization.CultureInfo.InvariantCulture ) ?? "",
	};
}
