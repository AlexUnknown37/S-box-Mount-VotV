using System;
using System.IO;

namespace Votv.Unreal;

/// <summary>CPU decoding to RGBA8 for the Unreal pixel formats s&box can't take directly.</summary>
public static class PixelDecoder
{
	/// <summary>Returns RGBA8 pixels, or null when the format isn't handled.</summary>
	public static byte[] ToRgba( string format, byte[] data, int width, int height )
	{
		var rgba = new byte[width * height * 4];
		switch ( format )
		{
			case "PF_B8G8R8A8":
				Need( data, width * height * 4 );
				for ( var i = 0; i < width * height; i++ )
				{
					rgba[i * 4] = data[i * 4 + 2]; rgba[i * 4 + 1] = data[i * 4 + 1];
					rgba[i * 4 + 2] = data[i * 4]; rgba[i * 4 + 3] = data[i * 4 + 3];
				}
				return rgba;

			case "PF_G8":
				Need( data, width * height );
				for ( var i = 0; i < width * height; i++ )
				{
					rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = data[i]; rgba[i * 4 + 3] = 255;
				}
				return rgba;

			case "PF_G16":
				Need( data, width * height * 2 );
				for ( var i = 0; i < width * height; i++ )
				{
					rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = data[i * 2 + 1]; rgba[i * 4 + 3] = 255;
				}
				return rgba;

			case "PF_FloatRGBA":
				Need( data, width * height * 8 );
				var halves = new ByteReader( data );
				for ( var i = 0; i < width * height * 4; i++ )
				{
					var v = halves.Half();
					rgba[i] = (byte)MathF.Round( float.IsNaN( v ) ? 0 : Math.Clamp( v, 0f, 1f ) * 255 );
				}
				return rgba;

			case "PF_DXT1":
				DecodeBlocks( data, width, height, 8, ( block, offset, pixels ) => DecodeColorBlock( block, offset, pixels, true ), rgba );
				return rgba;

			case "PF_DXT3":
				DecodeBlocks( data, width, height, 16, ( block, offset, pixels ) =>
				{
					DecodeColorBlock( block, offset + 8, pixels, false );
					// Explicit alpha: 16 4-bit values, low nibble first
					for ( var i = 0; i < 16; i++ ) pixels[i * 4 + 3] = (byte)(((block[offset + i / 2] >> (4 * (i & 1))) & 15) * 17);
				}, rgba );
				return rgba;

			case "PF_DXT5":
				DecodeBlocks( data, width, height, 16, ( block, offset, pixels ) =>
				{
					Span<byte> a = stackalloc byte[16];
					DecodeAlphaBlock( block, offset, a );
					DecodeColorBlock( block, offset + 8, pixels, false );
					for ( var i = 0; i < 16; i++ ) pixels[i * 4 + 3] = a[i];
				}, rgba );
				return rgba;

			case "PF_BC4":
				DecodeBlocks( data, width, height, 8, ( block, offset, pixels ) =>
				{
					Span<byte> a = stackalloc byte[16];
					DecodeAlphaBlock( block, offset, a );
					for ( var i = 0; i < 16; i++ ) { pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = a[i]; pixels[i * 4 + 3] = 255; }
				}, rgba );
				return rgba;

			case "PF_BC5":
				// Normal maps: X in R, Y in G, Z rebuilt
				DecodeBlocks( data, width, height, 16, ( block, offset, pixels ) =>
				{
					Span<byte> r = stackalloc byte[16];
					Span<byte> g = stackalloc byte[16];
					DecodeAlphaBlock( block, offset, r );
					DecodeAlphaBlock( block, offset + 8, g );
					for ( var i = 0; i < 16; i++ )
					{
						float x = r[i] / 127.5f - 1, y = g[i] / 127.5f - 1;
						var z = MathF.Sqrt( MathF.Max( 0, 1 - x * x - y * y ) );
						pixels[i * 4] = r[i]; pixels[i * 4 + 1] = g[i];
						pixels[i * 4 + 2] = (byte)MathF.Round( (z + 1) * 127.5f ); pixels[i * 4 + 3] = 255;
					}
				}, rgba );
				return rgba;
		}
		return null;
	}

	/// <summary>Byte size of one mip of a block-compressed format, or -1 if not block compressed.</summary>
	public static int BlockSize( string format ) => format switch
	{
		"PF_DXT1" or "PF_BC4" => 8,
		"PF_DXT3" or "PF_DXT5" or "PF_BC5" or "PF_BC7" => 16,
		_ => -1,
	};

	static void Need( byte[] data, int size )
	{
		if ( data.Length < size ) throw new InvalidDataException( $"Pixel data too small ({data.Length} < {size})" );
	}

	delegate void BlockFn( byte[] block, int offset, Span<byte> pixels );

	static void DecodeBlocks( byte[] data, int width, int height, int blockBytes, BlockFn decode, byte[] rgba )
	{
		var bw = (width + 3) / 4; var bh = (height + 3) / 4;
		Need( data, bw * bh * blockBytes );
		Span<byte> pixels = stackalloc byte[64];
		for ( var by = 0; by < bh; by++ )
			for ( var bx = 0; bx < bw; bx++ )
			{
				decode( data, (by * bw + bx) * blockBytes, pixels );
				for ( var py = 0; py < 4; py++ )
					for ( var px = 0; px < 4; px++ )
					{
						int x = bx * 4 + px, y = by * 4 + py;
						if ( x >= width || y >= height ) continue;
						var dst = (y * width + x) * 4; var src = (py * 4 + px) * 4;
						rgba[dst] = pixels[src]; rgba[dst + 1] = pixels[src + 1]; rgba[dst + 2] = pixels[src + 2]; rgba[dst + 3] = pixels[src + 3];
					}
			}
	}

	/// <summary>Nearest-neighbour upscale of RGBA8 pixels by an integer factor.</summary>
	public static byte[] Upscale( byte[] rgba, int width, int height, int factor )
	{
		var w = width * factor;
		var output = new byte[w * height * factor * 4];
		for ( var y = 0; y < height * factor; y++ )
			for ( var x = 0; x < w; x++ )
			{
				var src = ((y / factor) * width + x / factor) * 4;
				var dst = (y * w + x) * 4;
				output[dst] = rgba[src]; output[dst + 1] = rgba[src + 1]; output[dst + 2] = rgba[src + 2]; output[dst + 3] = rgba[src + 3];
			}
		return output;
	}

	/// <summary>BC1 colour block: two RGB565 endpoints and 16 2-bit indices.</summary>
	static void DecodeColorBlock( byte[] b, int o, Span<byte> pixels, bool punchThroughAlpha )
	{
		int c0 = b[o] | (b[o + 1] << 8), c1 = b[o + 2] | (b[o + 3] << 8);
		Span<int> r = stackalloc int[4]; Span<int> g = stackalloc int[4]; Span<int> bl = stackalloc int[4]; Span<int> a = stackalloc int[4];
		r[0] = (c0 >> 11) * 255 / 31; g[0] = ((c0 >> 5) & 63) * 255 / 63; bl[0] = (c0 & 31) * 255 / 31;
		r[1] = (c1 >> 11) * 255 / 31; g[1] = ((c1 >> 5) & 63) * 255 / 63; bl[1] = (c1 & 31) * 255 / 31;
		a[0] = a[1] = a[2] = a[3] = 255;
		if ( c0 > c1 || !punchThroughAlpha )
		{
			r[2] = (2 * r[0] + r[1]) / 3; g[2] = (2 * g[0] + g[1]) / 3; bl[2] = (2 * bl[0] + bl[1]) / 3;
			r[3] = (r[0] + 2 * r[1]) / 3; g[3] = (g[0] + 2 * g[1]) / 3; bl[3] = (bl[0] + 2 * bl[1]) / 3;
		}
		else
		{
			r[2] = (r[0] + r[1]) / 2; g[2] = (g[0] + g[1]) / 2; bl[2] = (bl[0] + bl[1]) / 2;
			r[3] = g[3] = bl[3] = 0; a[3] = 0;
		}
		var bits = (uint)(b[o + 4] | (b[o + 5] << 8) | (b[o + 6] << 16) | (b[o + 7] << 24));
		for ( var i = 0; i < 16; i++ )
		{
			var k = (int)((bits >> (2 * i)) & 3);
			pixels[i * 4] = (byte)r[k]; pixels[i * 4 + 1] = (byte)g[k]; pixels[i * 4 + 2] = (byte)bl[k]; pixels[i * 4 + 3] = (byte)a[k];
		}
	}

	/// <summary>BC4 / DXT5-alpha style block: two endpoints and 16 3-bit indices.</summary>
	static void DecodeAlphaBlock( byte[] b, int o, Span<byte> output )
	{
		int a0 = b[o], a1 = b[o + 1];
		Span<int> table = stackalloc int[8];
		table[0] = a0; table[1] = a1;
		if ( a0 > a1 ) for ( var i = 1; i < 7; i++ ) table[i + 1] = ((7 - i) * a0 + i * a1) / 7;
		else
		{
			for ( var i = 1; i < 5; i++ ) table[i + 1] = ((5 - i) * a0 + i * a1) / 5;
			table[6] = 0; table[7] = 255;
		}

		ulong bits = 0;
		for ( var i = 0; i < 6; i++ ) bits |= (ulong)b[o + 2 + i] << (8 * i);
		for ( var i = 0; i < 16; i++ ) output[i] = (byte)table[(int)((bits >> (3 * i)) & 7)];
	}
}
