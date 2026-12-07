namespace BackupZCrypt.Infrastructure.Passwords;

/// <summary>
/// Makes a password well-formed UTF-16 the way the key derivation reads it, so Passium, which refuses
/// text that is not well-formed, rates and checks the password that protects the archive. A password
/// field that cuts a pasted password at its maximum length can split a surrogate pair.
/// </summary>
internal static class WellFormedPassword
{
    /// <summary>
    /// The Unicode replacement character, which the key derivation encodes an unpaired surrogate as in
    /// UTF-8.
    /// </summary>
    internal const char ReplacementCharacter = '�';

    /// <summary>
    /// The first UTF-16 surrogate code unit.
    /// </summary>
    private const char FirstSurrogate = '\uD800';

    /// <summary>
    /// The last UTF-16 surrogate code unit.
    /// </summary>
    private const char LastSurrogate = '\uDFFF';

    /// <summary>
    /// Reports whether a password holds any surrogate, paired or not, so that only such a password is
    /// copied to be made well-formed.
    /// </summary>
    /// <param name="password">The password.</param>
    /// <returns><see langword="true"/> if the password holds a surrogate; otherwise <see langword="false"/>.</returns>
    internal static bool HasSurrogates(ReadOnlySpan<char> password)
    {
        return password.ContainsAnyInRange(FirstSurrogate, LastSurrogate);
    }

    /// <summary>
    /// Replaces every unpaired surrogate of a password with <see cref="ReplacementCharacter"/>, keeping
    /// every surrogate pair.
    /// </summary>
    /// <param name="password">The password to make well-formed in place.</param>
    internal static void ReplaceUnpairedSurrogates(Span<char> password)
    {
        for (var i = 0; i < password.Length; i++)
        {
            if (char.IsHighSurrogate(password[i]) && i + 1 < password.Length && char.IsLowSurrogate(password[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(password[i]))
            {
                password[i] = ReplacementCharacter;
            }
        }
    }
}
