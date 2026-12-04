using System;

namespace Votv.Unreal;

/// <summary>
/// prop_safeDoor_C's dial, statement for statement (docs/safe.md): @number, @dir and @pass with scrollUp / scrollDown,
/// addNum, checkNum and checkPass. Engine-free so tools/probe can self-check it ("probe safe").
/// </summary>
public sealed class SafeDial
{
	[Flags]
	public enum Step { None = 0, Committed = 1, Correct = 2, Reset = 4, Opened = 8 }

	public int Number;
	/// <summary>true after a scrollUp, false after a scrollDown (and after enter / a wrong code).</summary>
	public bool Dir;
	public string Pass = "";

	/// <summary>ui_safe.enter @134-@265: number 0, pass "", dir false.</summary>
	public void Enter() => (Number, Pass, Dir) = (0, "", false);

	/// <summary>
	/// scrollUp (ubergraph @1152) / scrollDown (@814), after tick_next: turning against @dir first sets @dir and enters the
	/// current number (pass += number, checkPass), then addNum(±1). <see cref="Step.Correct"/> is checkNum's tick_correct.
	/// </summary>
	public Step Scroll( bool up, string password )
	{
		var step = Step.None;
		if ( Dir != up )
		{
			Dir = up;
			Pass += Number.ToString();
			step = Step.Committed | CheckPass( password );
		}
		// addNum: number = (number + add + 10) % 10
		Number = (Number + (up ? 1 : -1) + 10) % 10;
		// checkNum: GetSubstring(password, len(pass), 1) == Conv_IntToString(number)
		if ( Pass.Length < password.Length && password[Pass.Length] == (char)('0' + Number) ) step |= Step.Correct;
		return step;
	}

	/// <summary>checkPass: once len(pass) == len(password), equal opens; otherwise pass "", dir false, number 0.</summary>
	Step CheckPass( string password )
	{
		if ( Pass.Length != password.Length ) return Step.None;
		if ( Pass == password ) return Step.Opened;
		(Pass, Dir, Number) = ("", false, 0);
		return Step.Reset;
	}

	/// <summary>prop_safe.ReceiveBeginPlay @64-@986: eight RandomIntegerInRange(0, 9) concatenated.</summary>
	public static string NewPassword()
	{
		var digits = new char[8];
		for ( var i = 0; i < digits.Length; i++ ) digits[i] = (char)('0' + System.Random.Shared.Next( 0, 10 ));
		return new string( digits );
	}

	/// <summary>openAnimationTL's length (TimelineLength).</summary>
	public const float OpenAnimLength = 2.5f;

	/// <summary>
	/// openAnimationTL track "a" at <paramref name="time"/> s: CurveFloat_0 is a cubic key (0, 0, leave tangent 0.5) to
	/// (2, 1, arrive tangent 0), held after; FRichCurve::Eval's Bezier with P1 = P0 + leave·Δt/3, P2 = P3 − arrive·Δt/3.
	/// </summary>
	public static float OpenAnim( float time )
	{
		var a = Math.Clamp( time / 2f, 0f, 1f );
		float p1 = 0.5f * 2f / 3f, p2 = 1f, b = 1 - a;
		return 3 * b * b * a * p1 + 3 * b * a * a * p2 + a * a * a;
	}
}
