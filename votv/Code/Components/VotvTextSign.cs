using System;
using System.Collections.Generic;

namespace Votv;

/// <summary>
/// A VotV TextRenderComponent (road sign blades, dish names, power box labels): saves only its text and look, and makes
/// an unsaved <see cref="TextRenderer"/> when enabled, so the map's ~100 labels add little to the saved scene.
/// <see cref="VotvLightCuller"/> hides it beyond <see cref="CullDistance"/>.
/// </summary>
/// <remarks>
/// The GameObject's rotation is already s&box's text frame (reads along -Y, faces -X): the map builder turns UE's
/// (faces +X, reads along -Y) by 180° yaw after mirroring Y.
/// </remarks>
[Title( "VotV Text Sign" ), Category( "Voices of the Void" ), Icon( "text_fields" )]
public sealed class VotvTextSign : Component
{
	/// <summary>Font pixels per glyph height; the world size comes from <see cref="Size"/>.</summary>
	const float FontSize = 64;

	[Property] public string Text { get; set; }
	[Property] public Color Color { get; set; } = Color.White;
	/// <summary>Glyph height in inches (UE WorldSize).</summary>
	[Property] public float Size { get; set; } = 8;
	[Property] public TextRenderer.HAlignment HorizontalAlignment { get; set; } = TextRenderer.HAlignment.Left;
	[Property] public TextRenderer.VAlignment VerticalAlignment { get; set; } = TextRenderer.VAlignment.Bottom;
	[Property] public float CullDistance { get; set; } = 2500;

	internal static readonly List<VotvTextSign> Live = new();
	TextRenderer _renderer;
	float _sunVis = 1f;
	VotvZones.Zone _zone;
	bool _zoneCached;

	internal bool IsVisible => _renderer.IsValid() && _renderer.Enabled;

	protected override void OnEnabled()
	{
		Live.Add( this );
		if ( string.IsNullOrWhiteSpace( Text ) ) return;
		_renderer = AddComponent<TextRenderer>();
		_renderer.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden | ComponentFlags.NotNetworked;
		_renderer.Text = Text;
		_renderer.Color = Color;
		_renderer.FontSize = FontSize;
		_renderer.Scale = Size / FontSize;
		_renderer.HorizontalAlignment = HorizontalAlignment;
		_renderer.VerticalAlignment = VerticalAlignment;
		_renderer.Billboard = TextRenderer.BillboardMode.None;
		_renderer.FogStrength = 1f;
	}

	/// <summary>A translated Blueprint's K2_SetText / SetHorizontalAlignment (VotvBlueprintActor's synced <c>.text</c>, <c>.halign</c>).</summary>
	internal void Set( string text, TextRenderer.HAlignment align )
	{
		(Text, HorizontalAlignment) = (text, align);
		if ( _renderer.IsValid() ) (_renderer.Text, _renderer.HorizontalAlignment) = (text, align);
		else if ( Enabled && !string.IsNullOrWhiteSpace( text ) ) { Enabled = false; Enabled = true; } // OnEnabled makes the renderer
	}

	protected override void OnDisabled()
	{
		Live.Remove( this );
		_renderer?.Destroy();
		_renderer = null;
	}

	/// <summary>Shows the text only within <see cref="CullDistance"/> of the camera, and refreshes sun/moon canopy occlusion.</summary>
	internal void Cull( Vector3 eye, DirectionalLight sun )
	{
		if ( !_renderer.IsValid() ) return;
		var near = WorldPosition.Distance( eye ) < CullDistance;
		if ( _renderer.Enabled != near ) _renderer.Enabled = near;
		if ( !near ) return;

		if ( !_zoneCached )
		{
			_zone = VotvZones.OfLight( WorldPosition );
			_zoneCached = true;
		}
		if ( _zone == VotvZones.Zone.Outdoor && sun.IsValid() && sun.Enabled )
		{
			var toSun = -sun.WorldRotation.Forward;
			var normal = -WorldRotation.Forward;
			if ( Vector3.Dot( normal, toSun ) > 0.02f )
			{
				var origin = WorldPosition + normal * 2.5f;
				var hit = Scene.Trace.Ray( origin, origin + toSun * 650f )
					.WithoutTags( "trigger", "water", "player" ).Run();
				_sunVis = hit.Hit ? 0.08f : 1f;
			}
			else _sunVis = 0f;
		}
		else _sunVis = 0f;
	}

	/// <summary>
	/// TextRenderer is unlit, so modulate its colour by real scene illumination (ambient, occluded sun/moon, nearby point
	/// lamps, and dynamic spotlights like flashlights and ATV headlights) so painted signs fade into the dark naturally.
	/// </summary>
	internal void UpdateLighting( DirectionalLight sun, float dayFactor, IReadOnlyList<PointLight> points, IReadOnlyList<SpotLight> spots )
	{
		if ( !IsVisible ) return;
		if ( !_zoneCached )
		{
			_zone = VotvZones.OfLight( WorldPosition );
			_zoneCached = true;
		}

		var pos = WorldPosition;
		// GameObject rotation faces -X (see class remarks).
		var normal = -WorldRotation.Forward;

		// Baseline ambient matching VotvDayNight's outdoor/indoor/underground probe levels so night signs match dark wood.
		Color light = _zone switch
		{
			VotvZones.Zone.Underground => new Color( 0.0012f, 0.0015f, 0.002f ),
			VotvZones.Zone.Base or VotvZones.Zone.Stairwell => Color.Lerp( new Color( 0.003f, 0.0035f, 0.005f ), new Color( 0.03f, 0.038f, 0.045f ), dayFactor ),
			_ => Color.Lerp( new Color( 0.0045f, 0.006f, 0.012f ), new Color( 0.24f, 0.30f, 0.38f ), dayFactor ),
		};

		// Direct sun or moonlight (attenuated by tree canopy occlusion sampled in Cull).
		if ( _zone == VotvZones.Zone.Outdoor && sun.IsValid() && sun.Enabled && _sunVis > 0.001f )
		{
			var toSun = -sun.WorldRotation.Forward;
			var ndl = MathF.Max( 0f, Vector3.Dot( normal, toSun ) );
			if ( ndl > 0f ) light += sun.LightColor * (ndl * _sunVis * 0.75f);
		}

		// Nearby active point lights (streetlamps, room ceiling lights, lanterns, glowsticks).
		if ( points is not null )
		{
			for ( var i = 0; i < points.Count; i++ )
			{
				var p = points[i];
				if ( !p.IsValid() || !p.Enabled || !p.GameObject.Active ) continue;
				var r = p.Radius;
				if ( r <= 1f ) continue;
				var delta = p.WorldPosition - pos;
				var distSq = delta.LengthSquared;
				if ( distSq >= r * r ) continue;
				var dist = MathF.Sqrt( distSq );
				var dir = dist > 0.1f ? delta / dist : normal;
				var wrap = MathF.Max( 0f, (Vector3.Dot( normal, dir ) + 0.2f) / 1.2f );
				var f = 1f - dist / r;
				light += p.LightColor * (f * f * wrap * 0.65f);
			}
		}

		// Active spotlights (player flashlight, ATV headlights, tower beams) — evaluated per frame for instant response.
		if ( spots is not null )
		{
			for ( var i = 0; i < spots.Count; i++ )
			{
				var s = spots[i];
				if ( !s.IsValid() || !s.Enabled || !s.GameObject.Active ) continue;
				var r = s.Radius;
				if ( r <= 1f ) continue;
				var delta = s.WorldPosition - pos;
				var distSq = delta.LengthSquared;
				if ( distSq >= r * r ) continue;
				var dist = MathF.Sqrt( distSq );
				var toLight = dist > 0.1f ? delta / dist : normal;
				var ndl = MathF.Max( 0f, Vector3.Dot( normal, toLight ) );
				if ( ndl <= 0.001f ) continue;
				var cosAngle = Vector3.Dot( -toLight, s.WorldRotation.Forward );
				var cosOuter = MathF.Cos( Math.Clamp( s.ConeOuter, 1f, 89f ) * (MathF.PI / 180f) );
				if ( cosAngle <= cosOuter ) continue;
				var cosInner = MathF.Cos( Math.Clamp( MathF.Min( s.ConeInner, s.ConeOuter ), 0.5f, 88.5f ) * (MathF.PI / 180f) );
				var cone = Math.Clamp( (cosAngle - cosOuter) / MathF.Max( 0.001f, cosInner - cosOuter ), 0f, 1f );
				var f = 1f - dist / r;
				light += s.LightColor * (f * f * cone * (ndl * 0.85f + 0.15f) * 1.15f);
			}
		}

		static float ToSrgb( float linear ) => MathF.Pow( Math.Clamp( linear, 0f, 1f ), 1f / 2.2f );
		var lit = new Color(
			Color.r * ToSrgb( light.r ),
			Color.g * ToSrgb( light.g ),
			Color.b * ToSrgb( light.b ),
			Color.a );

		var cur = _renderer.Color;
		if ( MathF.Abs( cur.r - lit.r ) > 0.004f || MathF.Abs( cur.g - lit.g ) > 0.004f || MathF.Abs( cur.b - lit.b ) > 0.004f )
			_renderer.Color = lit;
	}
}
