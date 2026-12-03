using System;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Converts a UTexture2D. Block-compressed formats go to the GPU as-is through a DDS wrapper
/// (the texture builder rejects compressed mip chains); the rest are decoded to RGBA8.
/// </summary>
class VotvTexture( string pakPath ) : ResourceLoader<VotvMount>
{
	public string PakPath { get; } = pakPath;

	static string FourCC( string format ) => format switch
	{
		"PF_DXT1" => "DXT1",
		"PF_DXT3" => "DXT3",
		"PF_DXT5" => "DXT5",
		"PF_BC4" => "ATI1",
		"PF_BC5" => "ATI2",
		_ => null,
	};

	protected override object Load()
	{
		var tex = TextureReader.Read( Host.Open( PakPath ) );
		var pointFiltered = IsPointFiltered( tex );

		if ( !pointFiltered && FourCC( tex.Format ) is { } fourcc )
			return TextureLoader.FromDds( BuildDds( tex, fourcc ) );

		var top = tex.Mips[0];
		var rgba = PixelDecoder.ToRgba( tex.Format, top.Data, top.Width, top.Height );
		if ( rgba is null )
		{
			Log.Warning( $"{PakPath}: pixel format {tex.Format} not supported yet" );
			return null;
		}

		// VotV renders these with nearest filtering; s&box's shaders filter linearly, so enlarge the pixels
		// enough that the smoothing only touches their edges.
		var width = top.Width; var height = top.Height;
		if ( pointFiltered )
		{
			var factor = Math.Max( 1, Math.Min( 4, MaxPointTexture / Math.Max( width, height ) ) );
			rgba = PixelDecoder.Upscale( rgba, width, height, factor );
			width *= factor; height *= factor;
		}

		return Texture.Create( width, height, tex.SRGB ? ImageFormat.RGBA8888 : ImageFormat.RGBA8888_LINEAR )
			.WithName( Path ).WithData( rgba ).WithMips().Finish();
	}

	const int MaxPointTexture = 1024;

	/// <summary>Unreal's Pixels2D group samples with nearest filtering unless the texture overrides it.</summary>
	static bool IsPointFiltered( TextureData tex )
	{
		var filter = tex.Properties.Get<string>( "Filter" ) ?? "";
		if ( filter.EndsWith( "TF_Nearest" ) ) return true;
		if ( filter.Length > 0 && !filter.EndsWith( "TF_Default" ) ) return false;
		return (tex.Properties.Get<string>( "LODGroup" ) ?? "").EndsWith( "TEXTUREGROUP_Pixels2D" );
	}

	/// <summary>A legacy DDS (FourCC header) holding the longest contiguous mip chain from the largest available mip.</summary>
	static byte[] BuildDds( TextureData tex, string fourcc )
	{
		var blockBytes = PixelDecoder.BlockSize( tex.Format );
		static int Blocks( int size ) => Math.Max( 1, (size + 3) / 4 );

		var chain = new List<TextureData.Mip>();
		foreach ( var mip in tex.Mips )
		{
			if ( mip.Data.Length < Blocks( mip.Width ) * Blocks( mip.Height ) * blockBytes ) break;
			if ( chain.Count > 0 && (mip.Width != Math.Max( 1, chain[^1].Width / 2 ) || mip.Height != Math.Max( 1, chain[^1].Height / 2 )) ) break;
			chain.Add( mip );
		}
		if ( chain.Count == 0 ) throw new InvalidDataException( "No usable mip data" );

		var payload = chain.Sum( m => Blocks( m.Width ) * Blocks( m.Height ) * blockBytes );
		var dds = new byte[128 + payload];
		void Int( int offset, int value ) => BitConverter.GetBytes( value ).CopyTo( dds, offset );

		dds[0] = (byte)'D'; dds[1] = (byte)'D'; dds[2] = (byte)'S'; dds[3] = (byte)' ';
		Int( 4, 124 );
		Int( 8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000 ); // caps, height, width, pixelformat, mipcount, linearsize
		Int( 12, chain[0].Height );
		Int( 16, chain[0].Width );
		Int( 20, Blocks( chain[0].Width ) * Blocks( chain[0].Height ) * blockBytes );
		Int( 28, chain.Count );
		Int( 76, 32 );
		Int( 80, 0x4 ); // DDPF_FOURCC
		for ( var i = 0; i < 4; i++ ) dds[84 + i] = (byte)fourcc[i];
		Int( 108, 0x1000 | 0x8 | 0x400000 ); // texture, complex, mipmap

		var offset = 128;
		foreach ( var mip in chain )
		{
			var size = Blocks( mip.Width ) * Blocks( mip.Height ) * blockBytes;
			Array.Copy( mip.Data, 0, dds, offset, size );
			offset += size;
		}
		return dds;
	}
}
