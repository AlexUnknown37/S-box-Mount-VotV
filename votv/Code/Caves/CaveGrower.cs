using System;
using System.Collections.Generic;
using System.Linq;
using Votv.Unreal;

namespace Votv.Caves;

public enum CaveNodeKind { Point, Split, Cap }

/// <summary>One cave node in Unreal centimeters. Node ids are indices in the grower's node list.</summary>
public sealed class CaveNode
{
	public int Id, Parent = -1, Next = -1;
	public CaveNodeKind Kind;
	public string Row;
	public float[] Position, Rotation;
	public float Scale, TangentStrength;
	public bool NoSeam;
}

public sealed class CaveGrower
{
	const float ViewerRange = 10000f, SplitRange = 5000f;
	const float PointTangentStrength = 5f;

	readonly Dictionary<string, CaveRow> _rows;
	readonly CaveRow _structDefault = CaveTable.StructDefault;
	readonly List<CaveNode> _nodes = new();
	readonly List<CaveNode> _tips = new();
	readonly List<CaveNode> _splits = new();
	readonly List<CapsuleChain> _chains = new();
	readonly List<(CaveRow Row, float Weight)> _eligible = new();
	CaveRow _activeRow;
	float _previousZ;
	uint _random;

	public CaveGrower( Dictionary<string, CaveRow> rows, int seed, float[] origin, float[] rotator, float scale )
	{
		_rows = rows;
		_random = unchecked((uint)seed);
		_previousZ = origin[2];
		_activeRow = _structDefault;
		Nodes = _nodes.AsReadOnly();
		AddSplit( NewNode( -1, _structDefault, CaveVector.Read( origin ), rotator.ToArray(), scale, PointTangentStrength ), _structDefault );
	}

	public IReadOnlyList<CaveNode> Nodes { get; }

	/// <summary>Advance the first nearest open tip within 10,000 cm of any viewer.</summary>
	public bool Step( IReadOnlyList<float[]> viewers )
	{
		var tip = NearestTip( viewers );
		if ( tip is null ) return false;
		_tips.Remove( tip );
		var row = SelectRow( tip );
		var length = Range( row.LengthMin, row.LengthMax );
		var scale = Range( row.ScaleMin, row.ScaleMax );
		var zBias = Math.Clamp( _previousZ, 0f, 1000f ) / 1000f;
		var yaw = Range( row.YawMin, row.YawMax );
		var pitch = Range( row.PitchMin, row.PitchMax );
		var active = CaveTransform.Rotation( tip.Rotation );
		var turn = CaveTransform.Rotation( new[] { pitch, yaw, 0f } );
		var doubleTurn = CaveTransform.Rotation( new[] { 2f * pitch, 2f * yaw, 0f } );
		var aim = CaveTransform.Angles( CaveTransform.Forward( doubleTurn.Then( active ) ) );
		var p = Math.Clamp( aim[0] + (-45f - aim[0]) * zBias, -90f, 90f );
		// UE's lerp extrapolates when the last factor exceeds one.
		aim[0] = p - 1.5f * p * (MathF.Abs( p ) / 90f * 10f);
		var position = CaveVector.Read( tip.Position ) + CaveTransform.Direction( turn, CaveTransform.Forward( active ) ) * length;
		_previousZ = position.Z;

		var split = Random() < 0.25f && !SplitNearby( position );
		var target = NewNode( tip.Id, row, position, aim, scale, split ? PointTangentStrength : length / 400f * row.TangentStrength );
		var chain = new CapsuleChain( tip, target );
		if ( !split && Overlaps( tip, chain ) )
		{
			tip.Kind = CaveNodeKind.Cap;
			return true;
		}

		tip.Next = target.Id;
		_chains.Add( chain );
		if ( split ) AddSplit( target, row );
		else
		{
			_nodes.Add( target );
			_tips.Add( target );
		}
		return true;
	}

	CaveNode NearestTip( IReadOnlyList<float[]> viewers )
	{
		CaveNode nearest = null;
		var best = ViewerRange * ViewerRange;
		foreach ( var tip in _tips )
		{
			var point = CaveVector.Read( tip.Position );
			foreach ( var viewer in viewers )
			{
				var distance = (point - CaveVector.Read( viewer )).LengthSquared;
				if ( distance < best || (nearest is null && distance == best) )
				{
					nearest = tip;
					best = distance;
				}
			}
		}
		return nearest;
	}

	CaveRow SelectRow( CaveNode tip )
	{
		var parentRow = tip.Row == _structDefault.Name ? _structDefault : _rows[tip.Row];
		_eligible.Clear();
		var total = 0f;
		foreach ( var (name, weight) in parentRow.Children )
		{
			if ( !_rows.TryGetValue( name, out var row ) || !HeightPasses( row ) ) continue;
			total += weight;
			_eligible.Add( (row, weight) );
		}
		var draw = Random() * total;
		foreach ( var (row, weight) in _eligible )
		{
			if ( weight >= draw ) return _activeRow = row;
			draw -= weight;
		}
		return _activeRow;
	}

	bool HeightPasses( CaveRow row ) => row.HeightRule switch
	{
		CaveHeightRule.Up => _previousZ > row.HeightPoint && (_previousZ < _previousZ + row.HeightExtend || row.HeightExtend == 0f),
		CaveHeightRule.Down => _previousZ < row.HeightPoint && (_previousZ > _previousZ - row.HeightExtend || row.HeightExtend == 0f),
		_ => true,
	};

	bool SplitNearby( CaveVector position )
	{
		foreach ( var split in _splits )
			if ( (position - CaveVector.Read( split.Position )).LengthSquared <= SplitRange * SplitRange ) return true;
		return false;
	}

	CaveNode NewNode( int parent, CaveRow row, CaveVector position, float[] angles, float scale, float tangentStrength ) => new()
	{
		Id = _nodes.Count, Parent = parent, Kind = CaveNodeKind.Point, Row = row.Name,
		Position = position.ToArray(), Rotation = angles, Scale = scale, TangentStrength = tangentStrength,
	};

	void AddSplit( CaveNode split, CaveRow row )
	{
		split.Kind = CaveNodeKind.Split;
		_nodes.Add( split );
		_splits.Add( split );
		var parent = CaveMesh.NodeTransform( split );
		for ( var i = 0; i < 3; i++ )
		{
			var arrow = CaveMesh.SplitArrow( i ).Then( parent );
			var tip = NewNode( split.Id, row, CaveTransform.Position( arrow ), CaveTransform.Angles( arrow ), split.Scale, PointTangentStrength );
			tip.NoSeam = true;
			_nodes.Add( tip );
			_tips.Add( tip );
		}
	}

	bool Overlaps( CaveNode tip, CapsuleChain candidate )
	{
		foreach ( var chain in _chains )
		{
			// A split arm has the incoming tunnel as its Blueprint prev.
			if ( chain.End == tip.Id || chain.End == tip.Parent || chain.Start == tip.Parent ) continue;
			if ( candidate.Overlaps( chain ) ) return true;
		}
		return false;
	}

	float Range( float min, float max ) => min + (max - min) * Random();

	float Random()
	{
		// Mulberry32, with a 24-bit float draw in [0, 1).
		unchecked
		{
			var bits = _random += 0x6D2B79F5u;
			bits = (bits ^ (bits >> 15)) * (bits | 1u);
			bits ^= bits + (bits ^ (bits >> 7)) * (bits | 61u);
			return ((bits ^ (bits >> 14)) >> 8) * (1f / 16777216f);
		}
	}
}
