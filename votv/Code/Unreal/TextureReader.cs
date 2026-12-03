using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

public sealed class TextureData
{
	public sealed class Mip
	{
		public int Width, Height;
		public byte[] Data;
	}

	/// <summary>Unreal pixel format name, e.g. "PF_DXT1", "PF_DXT5", "PF_BC5", "PF_B8G8R8A8".</summary>
	public string Format;
	public bool SRGB = true;
	public string CompressionSettings;
	/// <summary>Mips that have data, largest first.</summary>
	public List<Mip> Mips = new();
	public PropertyBag Properties;
	public int Width => Mips.Count > 0 ? Mips[0].Width : 0;
	public int Height => Mips.Count > 0 ? Mips[0].Height : 0;
}

public static class TextureReader
{
	public static TextureData Read( UnrealPackage pkg, UnrealPackage.Export export = null )
	{
		export ??= pkg.FindExport( "Texture2D" ) ?? throw new InvalidDataException( $"{pkg.Path}: no Texture2D export" );
		var r = pkg.ExportReader( export );
		var tex = new TextureData { Properties = PropertyReader.ReadTagged( pkg, r ) };
		tex.SRGB = tex.Properties.Get( "SRGB", true );
		tex.CompressionSettings = tex.Properties.Get<string>( "CompressionSettings" );
		PropertyReader.SkipObjectGuid( r );

		r.Skip( 2 ); // UTexture strip flags
		r.Skip( 2 ); // UTexture2D strip flags
		if ( !r.Bool32() ) throw new InvalidDataException( $"{pkg.Path}: texture not cooked" );

		var formatName = pkg.Name( r );
		if ( formatName == "None" ) throw new InvalidDataException( $"{pkg.Path}: no platform data" );
		r.I64(); // skip offset

		r.I32(); r.I32(); // SizeX, SizeY
		var packed = r.U32();
		tex.Format = r.FString();
		if ( (packed & (1u << 30)) != 0 ) r.Skip( 8 ); // opt data
		if ( (packed & (1u << 31)) != 0 ) throw new InvalidDataException( $"{pkg.Path}: cubemaps unsupported" );
		r.I32(); // FirstMipToSerialize

		var mipCount = r.I32();
		for ( var i = 0; i < mipCount; i++ )
		{
			r.Bool32(); // cooked
			var data = pkg.ReadBulkData( r );
			var w = r.I32(); var h = r.I32(); r.I32();
			if ( data is not null ) tex.Mips.Add( new TextureData.Mip { Width = w, Height = h, Data = data } );
		}

		if ( r.Bool32() ) throw new InvalidDataException( $"{pkg.Path}: virtual textures unsupported" );
		if ( tex.Mips.Count == 0 ) throw new InvalidDataException( $"{pkg.Path}: no mip data" );
		return tex;
	}
}
