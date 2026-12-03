using System;
using System.IO;

namespace Votv.Unreal;

/// <summary>
/// Little-endian reader over a byte array. Avoids BinaryReader/Encoding so it stays inside the s&box whitelist.
/// </summary>
public sealed class ByteReader
{
	readonly byte[] _data;
	public int Position;
	public int Length => _data.Length;
	public byte[] Data => _data;

	public ByteReader( byte[] data ) { _data = data; }

	void Need( int count )
	{
		if ( count < 0 || Position + count > _data.Length )
			throw new EndOfStreamException( $"Read of {count} bytes at {Position} past end ({_data.Length})" );
	}

	public void Skip( int count ) { Need( count ); Position += count; }

	public byte U8() { Need( 1 ); return _data[Position++]; }
	public short I16() { Need( 2 ); var v = BitConverter.ToInt16( _data, Position ); Position += 2; return v; }
	public ushort U16() { Need( 2 ); var v = BitConverter.ToUInt16( _data, Position ); Position += 2; return v; }
	public int I32() { Need( 4 ); var v = BitConverter.ToInt32( _data, Position ); Position += 4; return v; }
	public uint U32() { Need( 4 ); var v = BitConverter.ToUInt32( _data, Position ); Position += 4; return v; }
	public long I64() { Need( 8 ); var v = BitConverter.ToInt64( _data, Position ); Position += 8; return v; }
	public float F32() { Need( 4 ); var v = BitConverter.ToSingle( _data, Position ); Position += 4; return v; }
	public double F64() { Need( 8 ); var v = BitConverter.ToDouble( _data, Position ); Position += 8; return v; }
	public bool Bool32()
	{
		var v = I32();
		if ( v != 0 && v != 1 ) throw new InvalidDataException( $"Bad bool {v} at {Position - 4}" );
		return v == 1;
	}

	public float Half()
	{
		var h = U16();
		var sign = (h >> 15) != 0 ? -1f : 1f;
		var exp = (h >> 10) & 0x1f;
		var mant = h & 0x3ff;
		if ( exp == 0 ) return sign * mant * (1f / 16777216f); // 2^-24
		if ( exp == 31 ) return mant == 0 ? sign * float.PositiveInfinity : float.NaN;
		return sign * (1f + mant / 1024f) * MathF.Pow( 2, exp - 15 );
	}

	public byte[] Bytes( int count )
	{
		Need( count );
		var b = new byte[count];
		Array.Copy( _data, Position, b, 0, count );
		Position += count;
		return b;
	}

	public string FString()
	{
		var len = I32();
		if ( len == 0 ) return "";
		if ( len > 0 )
		{
			Need( len );
			var chars = new char[len - 1];
			for ( var i = 0; i < chars.Length; i++ ) chars[i] = (char)_data[Position + i];
			Position += len;
			return new string( chars );
		}

		len = -len;
		Need( len * 2 );
		var wide = new char[len - 1];
		for ( var i = 0; i < wide.Length; i++ ) wide[i] = (char)BitConverter.ToUInt16( _data, Position + i * 2 );
		Position += len * 2;
		return new string( wide );
	}
}
