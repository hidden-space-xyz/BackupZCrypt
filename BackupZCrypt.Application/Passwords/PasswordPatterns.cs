namespace BackupZCrypt.Application.Passwords;

/// <summary>
/// The predictable patterns a password guess estimate can find, each of which an attacker tries long
/// before brute force.
/// </summary>
[Flags]
public enum PasswordPatterns
{
    /// <summary>
    /// No predictable pattern was found.
    /// </summary>
    None = 0,

    /// <summary>
    /// A dictionary word, name, or well-known password, also when reversed or disguised with
    /// substitutions such as <c>p@ssw0rd</c>.
    /// </summary>
    CommonWord = 1,

    /// <summary>
    /// A run of evenly spaced characters, such as <c>abcd</c>, <c>1357</c>, or <c>zyx</c>.
    /// </summary>
    Sequence = 1 << 1,

    /// <summary>
    /// A walk across adjacent keys of a keyboard or keypad, such as <c>qwerty</c> or <c>1qaz2wsx</c>.
    /// </summary>
    KeyboardPattern = 1 << 2,

    /// <summary>
    /// A character or block of characters repeated, such as <c>aaaa</c> or <c>abcabc</c>.
    /// </summary>
    Repetition = 1 << 3,

    /// <summary>
    /// A date or a recent year, such as <c>19/12/1990</c> or <c>1984</c>.
    /// </summary>
    Date = 1 << 4,
}
