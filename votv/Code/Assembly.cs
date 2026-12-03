global using Sandbox;
global using Sandbox.Mounting;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Threading.Tasks;

namespace Votv;

internal static class VotvSyncFlags
{
#if VOTV_TRUSTED
	// The standalone build has no generated setters to notify the network system.
#pragma warning disable CS0618
	internal const SyncFlags Poll = SyncFlags.Query;
#pragma warning restore CS0618
#else
	internal const SyncFlags Poll = default;
#endif
}
