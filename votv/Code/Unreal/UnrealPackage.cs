using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

/// <summary>
/// A cooked UE4.27 package (.uasset + .uexp, optional .ubulk) loaded from a pak.
/// Only handles unversioned-file, tagged-property packages, which is what VotV ships.
/// </summary>
public sealed class UnrealPackage
{
	public sealed class Import
	{
		public string ClassPackage, ClassName, ObjectName;
		public int OuterIndex;
	}

	public sealed class Export
	{
		public int ClassIndex, SuperIndex, TemplateIndex, OuterIndex;
		public string ObjectName;
		public long SerialSize, SerialOffset;
		public uint ObjectFlags; // EObjectFlags (RF_Public 0x1, RF_ClassDefaultObject 0x10, RF_ArchetypeObject 0x20, ...)
		public string ClassName;
	}

	const uint PackageTag = 0x9E2A83C1;
	const uint PKG_FilterEditorOnly = 0x80000000;
	const uint PKG_UnversionedProperties = 0x2000;

	public string Path { get; }
	public UnrealPak Pak { get; }
	public string[] Names { get; private set; }
	public List<Import> Imports { get; } = new();
	public List<Export> Exports { get; } = new();
	public long BulkDataStartOffset { get; private set; }
	public int HeaderSize { get; private set; }

	/// <summary>uasset followed by uexp, the layout export offsets are relative to.</summary>
	public byte[] Data { get; private set; }

	byte[] _ubulk;

	/// <param name="path">Pak path without extension, e.g. "VotV/Content/meshes/barrel/crate".</param>
	/// <param name="headerOnly">Skip the .uexp: enough for names, imports and export classes, not export data.</param>
	public UnrealPackage( UnrealPak pak, string path, bool headerOnly = false )
	{
		Pak = pak;
		Path = path;

		var asset = pak.Read( path + ".uasset" ) ?? pak.Read( path + ".umap" )
			?? throw new FileNotFoundException( "Package not found", path );
		var uexp = headerOnly ? Array.Empty<byte>() : pak.Read( path + ".uexp" ) ?? Array.Empty<byte>();
		Data = new byte[asset.Length + uexp.Length];
		Array.Copy( asset, Data, asset.Length );
		Array.Copy( uexp, 0, Data, asset.Length, uexp.Length );

		ReadSummary( new ByteReader( asset ) );
	}

	void ReadSummary( ByteReader r )
	{
		if ( r.U32() != PackageTag ) throw new InvalidDataException( $"{Path}: not a package" );
		var legacy = r.I32();
		if ( legacy != -7 ) throw new InvalidDataException( $"{Path}: legacy version {legacy} unsupported" );
		r.I32(); // LegacyUE3Version
		var ue4 = r.I32();
		r.I32(); // licensee
		if ( ue4 != 0 ) throw new InvalidDataException( $"{Path}: versioned package ({ue4}) unsupported" );
		var customVersions = r.I32();
		r.Skip( customVersions * 20 );
		HeaderSize = r.I32();
		r.FString(); // FolderName
		var flags = r.U32();
		if ( (flags & PKG_FilterEditorOnly) == 0 ) throw new InvalidDataException( $"{Path}: not a cooked package" );
		if ( (flags & PKG_UnversionedProperties) != 0 ) throw new InvalidDataException( $"{Path}: unversioned properties unsupported" );

		var nameCount = r.I32(); var nameOffset = r.I32();
		r.I32(); r.I32(); // gatherable text
		var exportCount = r.I32(); var exportOffset = r.I32();
		var importCount = r.I32(); var importOffset = r.I32();
		r.I32(); // DependsOffset
		r.I32(); r.I32(); // soft package refs
		r.I32(); // searchable names
		r.I32(); // thumbnail table
		r.Skip( 16 ); // Guid
		var generations = r.I32();
		r.Skip( generations * 8 );
		SkipEngineVersion( r );
		SkipEngineVersion( r );
		r.U32(); // CompressionFlags
		if ( r.I32() != 0 ) throw new InvalidDataException( $"{Path}: compressed chunks unsupported" );
		r.U32(); // PackageSource
		var additional = r.I32();
		for ( var i = 0; i < additional; i++ ) r.FString();
		r.I32(); // AssetRegistryDataOffset
		BulkDataStartOffset = r.I64();

		Names = new string[nameCount];
		r.Position = nameOffset;
		for ( var i = 0; i < nameCount; i++ )
		{
			Names[i] = r.FString();
			r.Skip( 4 ); // hashes
		}

		r.Position = importOffset;
		for ( var i = 0; i < importCount; i++ )
		{
			Imports.Add( new Import
			{
				ClassPackage = Name( r ),
				ClassName = Name( r ),
				OuterIndex = r.I32(),
				ObjectName = Name( r ),
			} );
		}

		r.Position = exportOffset;
		for ( var i = 0; i < exportCount; i++ )
		{
			var e = new Export
			{
				ClassIndex = r.I32(),
				SuperIndex = r.I32(),
				TemplateIndex = r.I32(),
				OuterIndex = r.I32(),
				ObjectName = Name( r ),
			};
			e.ObjectFlags = r.U32();
			e.SerialSize = r.I64();
			e.SerialOffset = r.I64();
			r.Skip( 4 * 3 + 16 + 4 + 4 + 4 + 4 * 5 );
			Exports.Add( e );
		}

		foreach ( var e in Exports ) e.ClassName = ObjectName( e.ClassIndex ) ?? "Class";
	}

	static void SkipEngineVersion( ByteReader r )
	{
		r.Skip( 2 + 2 + 2 + 4 );
		r.FString();
	}

	public string Name( ByteReader r )
	{
		var index = r.I32();
		var number = r.I32();
		if ( index < 0 || index >= Names.Length ) throw new InvalidDataException( $"{Path}: bad name index {index} at {r.Position - 8}" );
		return number == 0 ? Names[index] : $"{Names[index]}_{number - 1}";
	}

	/// <summary>Name of the object a package index points at (negative = import, positive = export).</summary>
	public string ObjectName( int index )
	{
		if ( index < 0 && -index - 1 < Imports.Count ) return Imports[-index - 1].ObjectName;
		if ( index > 0 && index - 1 < Exports.Count ) return Exports[index - 1].ObjectName;
		return null;
	}

	public string ClassName( int index )
	{
		if ( index < 0 && -index - 1 < Imports.Count ) return Imports[-index - 1].ClassName;
		if ( index > 0 && index - 1 < Exports.Count ) return Exports[index - 1].ClassName;
		return null;
	}

	/// <summary>Full path of an imported object's package, e.g. "/Game/materials/crate_mat".</summary>
	public string ImportPackagePath( int index )
	{
		if ( index >= 0 || -index - 1 >= Imports.Count ) return null;
		var imp = Imports[-index - 1];
		while ( imp.OuterIndex < 0 && -imp.OuterIndex - 1 < Imports.Count )
			imp = Imports[-imp.OuterIndex - 1];
		return imp.ClassName == "Package" ? imp.ObjectName : null;
	}

	public ByteReader ExportReader( Export e )
	{
		var start = checked((int)e.SerialOffset);
		var size = checked((int)e.SerialSize);
		if ( start < 0 || start + size > Data.Length ) throw new InvalidDataException( $"{Path}: export {e.ObjectName} out of range" );
		var bytes = new byte[size];
		Array.Copy( Data, start, bytes, 0, size );
		return new ByteReader( bytes );
	}

	public Export FindExport( string className )
	{
		foreach ( var e in Exports )
			if ( e.ClassName == className ) return e;
		return null;
	}

	/// <summary>Reads an FByteBulkData header and returns its payload, or null when it has none.</summary>
	public byte[] ReadBulkData( ByteReader r )
	{
		const uint PayloadAtEndOfFile = 1 << 0, CompressedZlib = 1 << 1, Unused = 1 << 5, ForceInline = 1 << 6,
			SeparateFile = 1 << 8, Size64 = 1 << 13, DuplicateNonOptional = 1 << 14, BadDataVersion = 1 << 15,
			NoOffsetFixUp = 1 << 16, OptionalPayload = 1 << 11;

		var flags = r.U32();
		long count = (flags & Size64) != 0 ? r.I64() : r.I32();
		long sizeOnDisk = (flags & Size64) != 0 ? r.I64() : r.U32();
		var offset = r.I64();
		if ( (flags & NoOffsetFixUp) == 0 ) offset += BulkDataStartOffset;
		if ( (flags & BadDataVersion) != 0 ) r.Skip( 2 );
		if ( (flags & DuplicateNonOptional) != 0 ) r.Skip( 4 + ((flags & Size64) != 0 ? 8 : 4) + 8 );

		if ( count == 0 || sizeOnDisk == 0 || (flags & Unused) != 0 ) return null;
		if ( (flags & CompressedZlib) != 0 ) throw new InvalidDataException( $"{Path}: zlib bulk data unsupported" );
		if ( (flags & OptionalPayload) != 0 ) return null; // .uptnl, not shipped

		var size = checked((int)sizeOnDisk);
		if ( (flags & ForceInline) != 0 ) return r.Bytes( size );

		if ( (flags & SeparateFile) != 0 )
		{
			_ubulk ??= Pak.Read( Path + ".ubulk" ) ?? throw new FileNotFoundException( "Missing .ubulk", Path );
			if ( _ubulk.Length == size ) offset = 0;
			return Slice( _ubulk, offset, size );
		}

		if ( (flags & PayloadAtEndOfFile) != 0 ) return Slice( Data, offset, size );

		return r.Bytes( size );
	}

	static byte[] Slice( byte[] src, long offset, int size )
	{
		if ( offset < 0 || offset + size > src.Length ) throw new InvalidDataException( $"Bulk data {offset}+{size} out of range ({src.Length})" );
		var b = new byte[size];
		Array.Copy( src, offset, b, 0, size );
		return b;
	}
}
