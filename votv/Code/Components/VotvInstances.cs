using System;

namespace Votv;

/// <summary>
/// Draws many copies of one model as bare scene objects: no GameObject, renderer or collider per copy, which is what
/// made VotV's 64,000 foliage instances (32,638 pines alone) cost 75,000 GameObjects. Collision for the copies comes from
/// the cell's merged collision model; <see cref="VotvLightCuller"/> hides copies beyond <see cref="DrawDistance"/>.
/// </summary>
[Title( "VotV Instances" ), Category( "Voices of the Void" ), Icon( "forest" )]
public sealed class VotvInstances : Component
{
	[Property] public Model Model { get; set; }
	/// <summary>World transforms of the copies.</summary>
	[Property] public List<Transform> Instances { get; set; } = new();
	[Property] public bool CastShadows { get; set; } = true;
	/// <summary>Copies farther than this from the camera (inches, from their bounds) aren't drawn; 0 draws them always.</summary>
	[Property] public float DrawDistance { get; set; }

	/// <summary>Enabled instance sets of every scene, culled by <see cref="VotvLightCuller"/>.</summary>
	internal static readonly HashSet<VotvInstances> Live = new();

	readonly List<SceneObject> _objects = new();
	/// <summary>Per copy: squared distance within which it is drawn (DrawDistance plus its scaled radius).</summary>
	float[] _limits;
	BBox _bounds;
	float _radius;
	bool _anyVisible = true;

	protected override void OnEnabled()
	{
		if ( Model is null || Model.IsError ) return;
		_radius = Model.Bounds.Size.Length * 0.5f;
		var points = new List<Vector3>( Instances.Count );
		foreach ( var t in Instances )
		{
			var o = new SceneObject( Scene.SceneWorld, Model, t );
			o.Flags.CastShadows = CastShadows;
			_objects.Add( o );
			points.Add( t.Position );
		}
		_limits = Instances.Select( t => MathF.Pow( DrawDistance + _radius * MathF.Abs( t.Scale.x ), 2 ) ).ToArray();
		_bounds = BBox.FromPoints( points ).Grow( _radius * MathF.Max( 1, Instances.Count > 0 ? Instances.Max( i => MathF.Abs( i.Scale.x ) ) : 1 ) );
		_anyVisible = true;
		Live.Add( this );
	}

	protected override void OnDisabled()
	{
		Live.Remove( this );
		foreach ( var o in _objects ) o.Delete();
		_objects.Clear();
	}

	/// <summary>Shows the copies within <see cref="DrawDistance"/> of <paramref name="eye"/>; whole sets out of range cost one test.</summary>
	internal void Cull( Vector3 eye )
	{
		if ( DrawDistance <= 0 || _objects.Count == 0 ) return;
		var far = _bounds.ClosestPoint( eye ).Distance( eye ) > DrawDistance;
		if ( far )
		{
			if ( !_anyVisible ) return;
			foreach ( var o in _objects ) o.RenderingEnabled = false;
			_anyVisible = false;
			return;
		}
		_anyVisible = true;
		for ( var i = 0; i < _objects.Count; i++ )
		{
			var show = (Instances[i].Position - eye).LengthSquared < _limits[i];
			if ( _objects[i].RenderingEnabled != show ) _objects[i].RenderingEnabled = show;
		}
	}
}
