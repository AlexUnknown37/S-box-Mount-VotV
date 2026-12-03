using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

/// <summary>
/// Reads an uncompressed, unencrypted UE4 pak (version 8-11, with a full directory index).
/// </summary>
public sealed class UnrealPak : IDisposable
{
	public readonly struct Entry
	{
		public readonly long Offset;
		public readonly long Size;
		public Entry( long offset, long size ) { Offset = offset; Size = size; }
	}

	// Serialized FPakEntry header in front of each uncompressed, unencrypted file:
	// Offset, Size, UncompressedSize (3x int64), CompressionMethodIndex (uint32), Hash (20), bEncrypted (1), CompressionBlockSize (uint32)
	const int EntryHeaderSize = 8 + 8 + 8 + 4 + 20 + 1 + 4;
	const uint PakMagic = 0x5A6F12E1;

	readonly Stream _stream;
	readonly object _lock = new();

	/// <summary>Files keyed by lowercase path relative to the pak mount point, e.g. "votv/content/meshes/barrel/crate.uasset".</summary>
	public Dictionary<string, Entry> Files { get; } = new( StringComparer.OrdinalIgnoreCase );
	public int Version { get; private set; }

	public UnrealPak( Stream stream )
	{
		_stream = stream;
		ReadIndex();
	}

	byte[] ReadAt( long offset, int count )
	{
		var buffer = new byte[count];
		lock ( _lock )
		{
			_stream.Seek( offset, SeekOrigin.Begin );
			_stream.ReadExactly( buffer, 0, count );
		}
		return buffer;
	}

	void ReadIndex()
	{
		// v8+ footer: Guid(16) bEncryptedIndex(1) Magic(4) Version(4) IndexOffset(8) IndexSize(8) Hash(20) CompressionNames(5*32)
		const int footerSize = 16 + 1 + 4 + 4 + 8 + 8 + 20 + 5 * 32;
		var footer = new ByteReader( ReadAt( _stream.Length - footerSize, footerSize ) );
		footer.Skip( 16 );
		if ( footer.U8() != 0 ) throw new InvalidDataException( "Pak index is encrypted" );
		if ( footer.U32() != PakMagic ) throw new InvalidDataException( "Not a UE4 pak (bad magic)" );
		Version = footer.I32();
		if ( Version < 10 ) throw new InvalidDataException( $"Pak version {Version} unsupported (need 10+)" );
		var indexOffset = footer.I64();
		var indexSize = footer.I64();

		var index = new ByteReader( ReadAt( indexOffset, checked((int)indexSize) ) );
		var mountPoint = index.FString();
		index.I32(); // NumEntries
		index.I64(); // PathHashSeed
		if ( index.I32() != 0 ) index.Skip( 8 + 8 + 20 ); // path hash index
		if ( index.I32() == 0 ) throw new InvalidDataException( "Pak has no full directory index" );
		var dirOffset = index.I64();
		var dirSize = index.I64();
		index.Skip( 20 );
		var encoded = index.Bytes( index.I32() );

		var plainEntries = new List<Entry>();
		var plainCount = index.I32();
		for ( var i = 0; i < plainCount; i++ )
			plainEntries.Add( ReadPlainEntry( index ) );

		if ( mountPoint.StartsWith( "../../../" ) ) mountPoint = mountPoint[9..];

		var dir = new ByteReader( ReadAt( dirOffset, checked((int)dirSize) ) );
		var dirCount = dir.I32();
		for ( var d = 0; d < dirCount; d++ )
		{
			var dirName = dir.FString();
			var fileCount = dir.I32();
			for ( var f = 0; f < fileCount; f++ )
			{
				var fileName = dir.FString();
				var location = dir.I32();
				Entry entry;
				if ( location >= 0 ) entry = DecodeEntry( encoded, location );
				else if ( location == int.MinValue ) continue; // invalid entry
				else entry = plainEntries[-location - 1];

				Files[(mountPoint + dirName + fileName).TrimStart( '/' )] = entry;
			}
		}
	}

	static Entry ReadPlainEntry( ByteReader r )
	{
		var offset = r.I64();
		var size = r.I64();
		r.I64(); // uncompressed size
		var method = r.U32();
		r.Skip( 20 );
		if ( method != 0 ) throw new InvalidDataException( "Compressed pak entries are not supported" );
		if ( r.U8() != 0 ) throw new InvalidDataException( "Encrypted pak entries are not supported" );
		r.U32(); // block size
		return new Entry( offset + EntryHeaderSize, size );
	}

	static Entry DecodeEntry( byte[] encoded, int location )
	{
		var r = new ByteReader( encoded ) { Position = location };
		var value = r.U32();
		if ( (value & 0x3f) == 0x3f ) r.U32(); // explicit compression block size
		var method = (value >> 23) & 0x3f;
		var encrypted = (value >> 22) & 1;
		if ( method != 0 ) throw new InvalidDataException( "Compressed pak entries are not supported" );
		if ( encrypted != 0 ) throw new InvalidDataException( "Encrypted pak entries are not supported" );

		long offset = (value & (1u << 31)) != 0 ? r.U32() : r.I64();
		long size = (value & (1u << 30)) != 0 ? r.U32() : r.I64();
		return new Entry( offset + EntryHeaderSize, size );
	}

	public bool Exists( string path ) => Files.ContainsKey( path );

	public byte[] Read( string path )
	{
		if ( !Files.TryGetValue( path, out var e ) ) return null;
		return ReadAt( e.Offset, checked((int)e.Size) );
	}

	public byte[] Read( string path, long offset, int count )
	{
		if ( !Files.TryGetValue( path, out var e ) ) return null;
		if ( offset < 0 || offset + count > e.Size ) throw new ArgumentOutOfRangeException( nameof( offset ) );
		return ReadAt( e.Offset + offset, count );
	}

	public void Dispose() => _stream.Dispose();
}
