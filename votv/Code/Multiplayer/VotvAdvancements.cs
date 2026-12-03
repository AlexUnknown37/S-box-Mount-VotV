using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Votv;

/// <summary>
/// Host-authoritative VotV advancements (<c>list_advancements</c>, 14) and achievements (<c>list_achievements</c>, 88).
/// Tracks progress across all players, awards real point bonuses via <see cref="VotvReceiver"/>, broadcasts unlock
/// notifications, and powers the Laptop's Advancements tab.
/// </summary>
[Title( "VotV Advancements" ), Category( "Voices of the Void" ), Icon( "emoji_events" )]
public sealed class VotvAdvancements : Component
{
#pragma warning disable CS0618
	/// <summary>Synced JSON map of advancement/achievement id → current progress count.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string ProgressJson { get; set; } = "{}";
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Version { get; set; }
#pragma warning restore CS0618

	readonly Dictionary<string, int> _progress = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _unlocked = new( StringComparer.OrdinalIgnoreCase );
	string _cachedProgress;
	Dictionary<string, int> _clientView = new( StringComparer.OrdinalIgnoreCase );

	public static VotvAdvancements Find( Scene scene ) =>
		scene.IsValid() ? scene.GetAllComponents<VotvAdvancements>().FirstOrDefault() : null;

	public static void Record( Scene scene, string id, int delta = 1 )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( id ) || delta <= 0 ) return;
		var mgr = Find( scene );
		if ( !mgr.IsValid() ) return;
		mgr.HostRecord( id, delta );
	}

	public IReadOnlyDictionary<string, int> ReadProgress()
	{
		if ( Networking.IsHost ) return _progress;
		if ( _cachedProgress != ProgressJson )
		{
			_cachedProgress = ProgressJson;
			try { _clientView = JsonSerializer.Deserialize<Dictionary<string, int>>( ProgressJson ?? "{}" ) ?? new( StringComparer.OrdinalIgnoreCase ); }
			catch { _clientView = new( StringComparer.OrdinalIgnoreCase ); }
		}
		return _clientView;
	}

	public Dictionary<string, int> ExportState() => new( _progress, StringComparer.OrdinalIgnoreCase );

	public void ImportState( Dictionary<string, int> state )
	{
		if ( !Networking.IsHost || state == null ) return;
		_progress.Clear();
		_unlocked.Clear();
		foreach ( var (k, v) in state )
		{
			var def = FindDef( k );
			if ( def == null || v <= 0 ) continue;
			_progress[def.Id] = Math.Min( v, def.Target );
			if ( v >= def.Target ) _unlocked.Add( def.Id );
		}
		Publish();
	}

	static Unreal.VotvCatalog.Achievement FindDef( string id )
	{
		var cat = VotvPropCatalog.Catalog;
		if ( cat == null ) return null;
		return cat.Advancements.FirstOrDefault( a => a.Id.Equals( id, StringComparison.OrdinalIgnoreCase ) )
			?? cat.Achievements.FirstOrDefault( a => a.Id.Equals( id, StringComparison.OrdinalIgnoreCase ) );
	}

	void HostRecord( string id, int delta )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( id ) || delta <= 0 ) return;
		var def = FindDef( id );
		if ( def == null || _unlocked.Contains( def.Id ) ) return;
		var previous = _progress.GetValueOrDefault( def.Id );
		var next = previous + Math.Min( delta, def.Target - previous );
		_progress[def.Id] = next;
		if ( next >= def.Target && _unlocked.Add( def.Id ) )
		{
			if ( def.Award > 0 && VotvReceiver.Of( Scene ) is { } recv )
				recv.AddPoints( def.Award );
			BroadcastUnlock( def.DisplayName, def.Description ?? "", def.Award );
		}
		Publish();
	}

	void Publish()
	{
		ProgressJson = JsonSerializer.Serialize( _progress );
		Version++;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void BroadcastUnlock( string title, string desc, int award )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvAdvancements>()?.GetMethod( nameof( BroadcastUnlock ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( BroadcastUnlock ), TypeName = typeof( VotvAdvancements ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) },
				Resume = () => ShowUnlock( title, desc, award )
			};
			__rpc_Wrapper( in wrapped, title ?? "", desc ?? "", award );
			return;
		}
#endif
		ShowUnlock( title, desc, award );
	}

	void ShowUnlock( string title, string desc, int award )
	{
		var cam = Scene.Camera;
		VotvAudio.Play( "/Game/audio/effects/button_keypad_success", cam.IsValid() ? cam.WorldPosition : Vector3.Zero, .75f, 1.15f );
		var bonus = award > 0 ? $" (+{award} pts)" : "";
		VotvShared.ShowToast( $"★ Advancement Unlocked: {title}{bonus}" );
	}
}
