using System;

namespace Votv;

/// <summary>
/// One of the map's Unreal decals as an s&box <see cref="Decal"/>. Map scenes are serialized and loaded back, and a
/// runtime DecalDefinition doesn't survive that, so only these plain properties are saved and the engine component is
/// made (never saved or networked) when this is enabled.
/// </summary>
[Title( "VotV Decal" ), Category( "Voices of the Void" ), Icon( "wallpaper" )]
public sealed class VotvDecal : Component
{
	[Property] public string TextureUrl { get; set; }
	/// <summary>Width (local Y) and height (local Z) of the picture, inches.</summary>
	[Property] public Vector2 Size { get; set; }
	/// <summary>Full length of the box along local X, the projection axis, centred on this object; inches.</summary>
	[Property] public float Depth { get; set; }
	[Property] public Color Tint { get; set; } = Color.White;
	/// <summary>0..255, higher draws on top.</summary>
	[Property] public int SortLayer { get; set; } = 128;
	/// <summary>How much of the picture's colour replaces the surface's.</summary>
	[Property] public float ColorMix { get; set; } = 1f;
	[Property] public float Opacity { get; set; } = 1f;

	/// <summary>Enabled decals of every scene, distance culled by <see cref="VotvLightCuller"/>.</summary>
	internal static readonly HashSet<VotvDecal> Live = new();

	Decal _decal;

	protected override void OnEnabled()
	{
		var texture = string.IsNullOrEmpty( TextureUrl ) ? null : Texture.Load( TextureUrl );
		if ( texture is not { IsValid: true, IsError: false } ) return;

		_decal = GameObject.AddComponent<Decal>( false );
		_decal.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked | ComponentFlags.NotCloned;
		// With the definition 1 x 1, Size is the decal's size in inches
		_decal.Decals = new List<DecalDefinition> { new() { ColorTexture = texture, Width = 1, Height = 1 } };
		_decal.Size = Size;
		_decal.Depth = Depth;
		_decal.Rotation = 0f; // the engine's default is a random roll
		_decal.ColorTint = Tint.WithAlpha( Opacity );
		_decal.ColorMix = ColorMix;
		_decal.SortLayer = (uint)Math.Clamp( SortLayer, 0, 255 );
		// As Unreal's DBuffer decals: everything inside the box is painted, whichever way it faces
		_decal.AttenuationAngle = 0;
		_decal.Enabled = true;
		Live.Add( this );
	}

	protected override void OnDisabled()
	{
		Live.Remove( this );
		_decal?.Destroy();
		_decal = null;
	}

	/// <summary>Switches the engine decal off once it is too far to make out (30 half diagonals, within 125 to 670 ft).</summary>
	internal void Cull( Vector3 eye )
	{
		if ( !_decal.IsValid() ) return;
		var range = Math.Clamp( Size.Length * 15f, 1500f, 8000f );
		var on = (WorldPosition - eye).LengthSquared < range * range;
		if ( _decal.Enabled != on ) _decal.Enabled = on;
	}

	// ---------------------------------------------------------------- posters (poster_C)

	/// <summary>poster_C's Decal (DecalSize 4, 125, 125 cm) as a picture size and full depth, inches.</summary>
	internal static readonly Vector2 PosterSize = new Vector2( 250, 250 ) / 2.54f;
	internal const float PosterDepth = 8 / 2.54f;

	/// <summary>
	/// Makes a poster decal something to take off the wall: poster_C's "coll" box (BoxExtent 10, 25, 25 cm), as a thin
	/// trigger so it never blocks, and its metadata. The item in hand is the poster's own prop mesh (meshes/poster/poster_N).
	/// </summary>
	internal static void MakePoster( GameObject go, string texture )
	{
		var box = go.AddComponent<BoxCollider>();
		(box.Scale, box.IsTrigger, box.Static) = (new Vector3( 1, 50 / 2.54f, 50 / 2.54f ), true, true);
		var meta = go.AddComponent<VotvPropMeta>();
		(meta.DisplayName, meta.ActorClass, meta.Kind, meta.CanCollect, meta.Weight, meta.ModelPath) =
			("Poster", "poster_C", VotvItemKind.Poster, true, .2f, PosterModel( texture ));
	}

	/// <summary>A networked wall poster as the host places it (spawned by the caller).</summary>
	internal static GameObject CreatePoster( string texture, Vector3 position, Rotation rotation )
	{
		var go = new GameObject( false, "Poster" ) { NetworkMode = NetworkMode.Object, WorldPosition = position, WorldRotation = rotation };
		var decal = go.AddComponent<VotvDecal>();
		(decal.TextureUrl, decal.Size, decal.Depth) = (texture, PosterSize, PosterDepth);
		MakePoster( go, texture );
		go.Enabled = true;
		return go;
	}

	internal const string RolledPosterModel = "mount://votv/meshes/poster/poster.vmdl";

	// poster_C.setPoster shows lib.getPosters(@type) = meshes/poster/tex_poster_N; prop_poster_C carries mesh poster_N.
	internal static bool IsPosterTexture( string url ) => url is { Length: < 256 } && url.StartsWith( "mount://votv/", StringComparison.OrdinalIgnoreCase )
		&& url.EndsWith( ".vtex", StringComparison.OrdinalIgnoreCase );

	internal static string PosterModel( string texture )
	{
		if ( !IsPosterTexture( texture ) ) return RolledPosterModel;
		if ( texture.Contains( "/meshes/poster/tex_poster_", StringComparison.OrdinalIgnoreCase ) )
		{
			var specific = texture.Replace( "/tex_poster_", "/poster_", StringComparison.OrdinalIgnoreCase )[..^".vtex".Length] + ".vmdl";
			if ( Model.Load( specific ) is { IsError: false } ) return specific;
		}
		return RolledPosterModel;
	}

	/// <summary>The picture a carried poster puts on the wall: its wall decal's, else the one its prop mesh pairs with.</summary>
	internal static string PosterTexture( VotvItem item )
	{
		if ( item?.Stashed?.GetComponent<VotvDecal>( true ) is { } decal ) return decal.TextureUrl;
		var model = item?.ModelPath;
		if ( model is null || !model.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) || !model.Contains( "/meshes/poster/poster_", StringComparison.OrdinalIgnoreCase ) ) return null;
		var texture = model.Replace( "/poster_", "/tex_poster_", StringComparison.OrdinalIgnoreCase )[..^".vmdl".Length] + ".vtex";
		return IsPosterTexture( texture ) ? texture : null;
	}
}
