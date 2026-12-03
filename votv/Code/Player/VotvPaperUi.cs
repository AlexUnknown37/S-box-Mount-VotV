using Sandbox.UI.Construct;

namespace Votv;

/// <summary>VotV's readable note sheet.</summary>
static class VotvPaperUi
{
	public static void Open( VotvPlayerSystem system, string title, string body )
	{
		if ( !system.Player.IsValid() ) return;
		system.OpenModal( "paper", root =>
		{
			var sheet = root.Add.Panel( "paper" );
			sheet.Add.Label( string.IsNullOrWhiteSpace( title ) ? "Note" : title, "paper-title" );
			var scroll = sheet.Add.Panel( "paper-body" );
			scroll.Add.Label( string.IsNullOrWhiteSpace( body ) ? "The page is blank." : body.Replace( "\r", "" ), "paper-text" );
			sheet.Add.Panel( "fold" );
			sheet.Add.Panel( "fold low" );
			VotvUi.Button( sheet, "Close [Esc]", system.CloseModal );
		} );
		VotvShared.Play( "paper", system.Player.EyePosition );
	}
}
