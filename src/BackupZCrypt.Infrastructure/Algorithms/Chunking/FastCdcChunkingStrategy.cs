using System.Buffers;
using System.Runtime.CompilerServices;

using BackupZCrypt.Application.Algorithms;
using BackupZCrypt.Domain.Archive;

namespace BackupZCrypt.Infrastructure.Algorithms.Chunking;

/// <summary>
/// Content-defined chunking strategy implementing the FastCDC algorithm. A rolling Gear
/// hash places cut points at data-dependent boundaries so that unchanged regions produce
/// stable chunks (enabling deduplication), with chunk sizes constrained to a fixed
/// minimum/target/maximum range. Reads are buffered through a pooled window no larger than the
/// stream needs, and every chunk is handed over in a pooled buffer, so chunking allocates nothing
/// per chunk and holds little memory for a small file.
/// </summary>
internal sealed class FastCdcChunkingStrategy : IChunkingStrategy
{
    /// <summary>
    /// The desired average chunk size in bytes (1 MiB). Cut points become far more likely once a
    /// chunk reaches this length, which centers the size distribution on the target.
    /// </summary>
    private const int ChunkTargetSize = 1 * 1024 * 1024;

    /// <summary>
    /// The minimum chunk length in bytes (256 KiB). No cut point is searched for before this
    /// offset, so only the final chunk of a stream can be shorter.
    /// </summary>
    private const int ChunkMinSize = 256 * 1024;

    /// <summary>
    /// The longest chunk in bytes (4 MiB). A boundary is forced here when the rolling hash has not
    /// produced one, which bounds both the read buffer and the memory held per chunk.
    /// </summary>
    private const int ChunkMaxSize = BackupConstants.MaximumChunkSize;

    /// <summary>
    /// The strict cut-point mask (22 set bits) applied while a chunk is still shorter than
    /// <see cref="ChunkTargetSize"/>, making an early boundary a roughly one-in-four-million event.
    /// </summary>
    private const ulong MaskSmall = 0x0000D93767537000UL;

    /// <summary>
    /// The lenient cut-point mask (18 set bits) applied once a chunk has passed
    /// <see cref="ChunkTargetSize"/>, which makes a boundary sixteen times likelier per byte.
    /// </summary>
    private const ulong MaskLarge = 0x0000D90707537000UL;

    /// <summary>
    /// <see cref="MaskSmall"/> shifted left one bit, compensating for the extra shift the
    /// two-bytes-per-step hash carries at even offsets.
    /// </summary>
    private const ulong MaskSmallShifted = MaskSmall << 1;

    /// <summary>
    /// <see cref="MaskLarge"/> shifted left one bit, compensating for the extra shift the
    /// two-bytes-per-step hash carries at even offsets.
    /// </summary>
    private const ulong MaskLargeShifted = MaskLarge << 1;

    /// <summary>
    /// The Gear table: one pseudo-random 64-bit value per possible byte value, mixed into the
    /// rolling hash as each byte is consumed. These values must stay fixed, because changing them
    /// moves every boundary and defeats deduplication against chunks already stored in a backup.
    /// </summary>
    private static readonly ulong[] Gear =
    [
        0x3B5D3C7D207E37DCUL,
        0x784D68BA91123086UL,
        0xCD52880F882E7298UL,
        0xEACF8E4E19FDCCA7UL,
        0xC31F385DFBD1632BUL,
        0x1D5F27001E25ABE6UL,
        0x83130BDE3C9AD991UL,
        0xC4B225676E9B7649UL,
        0xAA329B29E08EB499UL,
        0xB67FCBD21E577D58UL,
        0x0027BAAADA2ACF6BUL,
        0xE3EF2D5AC73C2226UL,
        0x0890F24D6ED312B7UL,
        0xA809E036851D7C7EUL,
        0xF0A6FE5E0013D81BUL,
        0x1D026304452CEC14UL,
        0x03864632648E248FUL,
        0xCDAACF3DCD92B9B4UL,
        0xF5E012E63C187856UL,
        0x8862F9D3821C00B6UL,
        0xA82F7338750F6F8AUL,
        0x1E583DC6C1CB0B6FUL,
        0x7A3145B69743A7F1UL,
        0xABB20FEE404807EBUL,
        0xB14B3CFE07B83A5DUL,
        0xB9DC27898ADB9A0FUL,
        0x3703F5E91BAA62BEUL,
        0xCF0BB866815F7D98UL,
        0x3D9867C41EA9DCD3UL,
        0x1BE1FA65442BF22CUL,
        0x14300DA4C55631D9UL,
        0xE698E9CBC6545C99UL,
        0x4763107EC64E92A5UL,
        0xC65821FC65696A24UL,
        0x76196C064822F0B7UL,
        0x485BE841F3525E01UL,
        0xF652BC9C85974FF5UL,
        0xCAD8352FACE9E3E9UL,
        0x2A6ED1DCEB35E98EUL,
        0xC6F483BADC11680FUL,
        0x3CFD8C17E9CF12F1UL,
        0x89B83C5E2EA56471UL,
        0xAE665CFD24E392A9UL,
        0xEC33C4E504CB8915UL,
        0x3FB9B15FC9FE7451UL,
        0xD7FD1FD1945F2195UL,
        0x31ADE0853443EFD8UL,
        0x255EFC9863E1E2D2UL,
        0x10EAB6008D5642CFUL,
        0x46F04863257AC804UL,
        0xA52DC42A789A27D3UL,
        0xDAAADF9CE77AF565UL,
        0x6B479CD53D87FEBBUL,
        0x6309E2D3F93DB72FUL,
        0xC5738FFBAA1FF9D6UL,
        0x6BD57F3F25AF7968UL,
        0x67605486D90D0A4AUL,
        0xE14D0B9663BFBDAEUL,
        0xB7BBD8D816EB0414UL,
        0xDEF8A4F16B35A116UL,
        0xE7932D85AAAFFED6UL,
        0x08161CBAE90CFD48UL,
        0x855507BEB294F08BUL,
        0x91234EA6FFD399B2UL,
        0xAD70CF4B2435F302UL,
        0xD289A97565BC2D27UL,
        0x8E558437FFCA99DEUL,
        0x96D2704B7115C040UL,
        0x0889BBCDFC660E41UL,
        0x5E0D4E67DC92128DUL,
        0x72A9F8917063ED97UL,
        0x438B69D409E016E3UL,
        0xDF4FED8A5D8A4397UL,
        0x00F41DCF41D403F7UL,
        0x4814EB038E52603FUL,
        0x9DAFBACC58E2D651UL,
        0xFE2F458E4BE170AFUL,
        0x4457EC414DF6A940UL,
        0x06E62F1451123314UL,
        0xBD1014D173BA92CCUL,
        0xDEF318E25ED57760UL,
        0x9FEA0DE9DFCA8525UL,
        0x459DE1E76C20624BUL,
        0xAEEC189617E2D666UL,
        0x126A2C06AB5A83CBUL,
        0xB1321532360F6132UL,
        0x65421503DBB40123UL,
        0x2D67C287EA089AB3UL,
        0x6C93BFF5A56BD6B6UL,
        0x4FFB2036CAB6D98DUL,
        0xCE7B785B1BE7AD4FUL,
        0xEDB42EF6189FD163UL,
        0xDC905288703988F6UL,
        0x365F9C1D2C691884UL,
        0xC640583680D99BFEUL,
        0x3CD4624C07593EC6UL,
        0x7F1EA8D85D7C5805UL,
        0x014842D480B57149UL,
        0x0B649BCB5A828688UL,
        0xBCD5708ED79B18F0UL,
        0xE987C862FBD2F2F0UL,
        0x982731671F0CD82CUL,
        0xBAF13E8B16D8C063UL,
        0x8EA3109CBD951BBAUL,
        0xD141045BFB385CADUL,
        0x2ACBC1A0AF1F7D30UL,
        0xE6444D89DF03BFDFUL,
        0xA18CC771B8188FF9UL,
        0x9834429DB01C39BBUL,
        0x214ADD07FE086A1FUL,
        0x8F07C19B1F6B3FF9UL,
        0x56A297B1BF4FFE55UL,
        0x94D558E493C54FC7UL,
        0x40BFC24C764552CBUL,
        0x931A706F8A8520CBUL,
        0x32229D322935BD52UL,
        0x2560D0F5DC4FEFAFUL,
        0x9DBCC48355969BB6UL,
        0x0FD81C3985C0B56AUL,
        0xE03817E1560F2BDAUL,
        0xC1BB4F81D892B2D5UL,
        0xB0C4864F4E28D2D7UL,
        0x3ECC49F9D9D6C263UL,
        0x51307E99B52BA65EUL,
        0x8AF2B688DA84A752UL,
        0xF5D72523B91B20B6UL,
        0x6D95FF1FF4634806UL,
        0x562F21555458339AUL,
        0xC0CE47F889336346UL,
        0x487823E5089B40D8UL,
        0xE4727C7EBC6D9592UL,
        0x5A8F7277E94970BAUL,
        0xFCA2F406B1C8BB50UL,
        0x5B1F8A95F1791070UL,
        0xD304AF9FC9028605UL,
        0x5440AB7FC930E748UL,
        0x312D25FBCA2AB5A1UL,
        0x10F4A4B234A4D575UL,
        0x90301D55047E7473UL,
        0x3B6372886C61591EUL,
        0x293402B77C444E06UL,
        0x451F34A4D3E97DD7UL,
        0x3158D814D81BC57BUL,
        0x034942425B9BDA69UL,
        0xE2032FF9E532D9BBUL,
        0x62AE066B8B2179E5UL,
        0x9545E10C2F8D71D8UL,
        0x7FF7483EB2D23FC0UL,
        0x00945FCEBDC98D86UL,
        0x8764BBBE99B26CA2UL,
        0x1B1EC62284C0BFC3UL,
        0x58E0FCC4F0AA362BUL,
        0x5F4ABEFA878D458DUL,
        0xFD74AC2F9607C519UL,
        0xA4E3FB37DF8CBFA9UL,
        0xBF697E43CAC574E5UL,
        0x86F14A3F68F4CD53UL,
        0x24A23D076F1CE522UL,
        0xE725CD8048868CC8UL,
        0xBF3C729EB2464362UL,
        0xD8F6CD57B3CC1ED8UL,
        0x6329E52425541577UL,
        0x62AA688AD5AE1AC0UL,
        0x0A242566269BF845UL,
        0x168B1A4753ACA74BUL,
        0xF789AFEFFF2E7E3CUL,
        0x6C3362093B6FCCDBUL,
        0x4CE8F50BD28C09B2UL,
        0x006A2DB95AE8AA93UL,
        0x975B0D623C3D1A8CUL,
        0x18605D3935338C5BUL,
        0x5BB6F6136CAD3C71UL,
        0x0F53A20701F8D8A6UL,
        0xAB8C5AD2E7E93C67UL,
        0x40B5AC5127ACAA29UL,
        0x8C7BF63C2075895FUL,
        0x78BD9F7E014A805CUL,
        0xB2C9E9F4F9C8C032UL,
        0xEFD6049827EB91F3UL,
        0x2BE459F482C16FBDUL,
        0xD92CE0C5745AAA8CUL,
        0x0AAA8FB298D965B9UL,
        0x2B37F92C6C803B15UL,
        0x8C54A5E94E0F0E78UL,
        0x95F9B6E90C0A3032UL,
        0xE7939FAA436C7874UL,
        0xD16BFE8F6A8A40C9UL,
        0x44982B86263FD2FAUL,
        0xE285FB39F984E583UL,
        0x779A8DF72D7619D3UL,
        0xF2D79A8DE8D5DD1EUL,
        0xD1037354D66684E2UL,
        0x004C82A4E668A8E5UL,
        0x31D40A7668B044E6UL,
        0xD70578538BD02C11UL,
        0xDB45431078C5F482UL,
        0x977121BB7F6A51ADUL,
        0x73D5CCBD34EFF8DDUL,
        0xE437A07D356E17CDUL,
        0x47B2782043C95627UL,
        0x9FB251413E41D49AUL,
        0xCCD70B60652513D3UL,
        0x1C95B31E8A1B49B2UL,
        0xCAE73DFD1BCB4C1BUL,
        0x34D98331B1F5B70FUL,
        0x784E39F22338D92FUL,
        0x18613D4A064DF420UL,
        0xF1D8DAE25F0BCEBEUL,
        0x33F77C15AE855EFCUL,
        0x3C88B3B912EB109CUL,
        0x956A2EC96BAFEEA5UL,
        0x1AA005B5E0AD0E87UL,
        0x5500D70527C4BB8EUL,
        0xE36C57196421CC44UL,
        0x13C4D286CC36EE39UL,
        0x5654A23D818B2A81UL,
        0x77B1DC13D161ABDCUL,
        0x734F44DE5F8D5EB5UL,
        0x60717E174A6C89A2UL,
        0xD47D9649266A211EUL,
        0x5B13A4322BB69E90UL,
        0xF7669609F8B5FC3CUL,
        0x21E6AC55BEDCDAC9UL,
        0x9B56B62B61166DEAUL,
        0xF48F66B939797E9CUL,
        0x35F332F9C0E6AE9AUL,
        0xCC733F6A9A878DB0UL,
        0x3DA161E41CC108C2UL,
        0xB7D74AE535914D51UL,
        0x4D493B0B11D36469UL,
        0xCE264D1DFBA9741AUL,
        0xA9D1F2DC7436DC06UL,
        0x70738016604C2A27UL,
        0x231D36E96E93F3D5UL,
        0x7666881197838D19UL,
        0x4A2A83090AAAD40CUL,
        0xF1E761591668B35DUL,
        0x7363236497F730A7UL,
        0x301080E37379DD4DUL,
        0x502DEA2971827042UL,
        0xC2C5EB858F32625FUL,
        0x786AFB9EDFAFBDFFUL,
        0xDAEE0D868490B2A4UL,
        0x617366B3268609F6UL,
        0xAE0E35A0FE46173EUL,
        0xD1A07DE93E824F11UL,
        0x079B8B115EA4CCA8UL,
        0x93A99274558FAEBBUL,
        0xFB1E6E22E08A03B3UL,
        0xEA635FDBA3698DD0UL,
        0xCF53659328503A5CUL,
        0xCDE3B31E6FD5D780UL,
        0x8E3E4221D3614413UL,
        0xEF14D0D86BF1A22CUL,
        0xE1D830D3F16C5DDBUL,
        0xAABD2B2A451504E1UL,
    ];

    /// <summary>
    /// <see cref="Gear"/> with every entry pre-shifted left one bit, used for the first byte of each
    /// two-byte step so that the shift is not repeated for every byte scanned.
    /// </summary>
    private static readonly ulong[] GearLs = CreateShiftedGearTable();

    /// <summary>
    /// Splits the source stream into content-defined chunks, yielding each chunk as it is
    /// produced. Boundaries are chosen by the FastCDC rolling hash; only the final chunk may be
    /// shorter than the minimum size.
    /// </summary>
    /// <param name="source">The stream to chunk.</param>
    /// <param name="cancellationToken">A token to cancel the enumeration.</param>
    /// <returns>
    /// An asynchronous sequence of chunk buffers covering the stream in order, each owned by the
    /// consumer, which disposes of it to wipe it and return it to the pool.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public IAsyncEnumerable<IMemoryOwner<byte>> ChunkAsync(
        Stream source,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        return ChunkCoreAsync(source, cancellationToken);
    }

    /// <summary>
    /// Returns how large a window the chunking loop starts with: the bytes left in a stream whose
    /// length is known, plus one so the end of the stream is seen without growing the window, and
    /// <see cref="ChunkMaxSize"/> otherwise or at most.
    /// </summary>
    /// <remarks>
    /// A small file therefore holds a window no larger than itself while it is chunked, so many small
    /// files can be chunked at once without each taking a full four-megabyte window.
    /// </remarks>
    /// <param name="source">The stream to chunk.</param>
    /// <returns>The initial window size in bytes.</returns>
    internal static int InitialWindowSize(Stream source)
    {
        if (!source.CanSeek)
        {
            return ChunkMaxSize;
        }

        var remaining = source.Length - source.Position;

        return (int)Math.Clamp(remaining + 1, 1, ChunkMaxSize);
    }

    /// <summary>
    /// Runs the chunking loop: refills a pooled window up to <see cref="ChunkMaxSize"/>, growing it
    /// when a stream turns out longer than its length announced, hands over a copy of the chunk ending
    /// at the boundary found in it, then shifts the unconsumed bytes back to the front.
    /// </summary>
    /// <remarks>
    /// A boundary is only searched for once the window holds <see cref="ChunkMaxSize"/> bytes or the
    /// stream has ended, exactly as with a window of full size from the start, so the size of the
    /// window never moves a boundary. The window is wiped when the enumeration ends.
    /// </remarks>
    /// <param name="source">The stream to chunk.</param>
    /// <param name="cancellationToken">A token to cancel the enumeration.</param>
    /// <returns>An asynchronous sequence of chunk buffers covering the stream in order.</returns>
    private static async IAsyncEnumerable<IMemoryOwner<byte>> ChunkCoreAsync(
        Stream source,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var window = PooledBuffer.Rent(InitialWindowSize(source));
        var bufferedLength = 0;
        var eof = false;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                while (!eof && bufferedLength < ChunkMaxSize)
                {
                    if (bufferedLength == window.Length)
                    {
                        window = Grow(window, bufferedLength);
                    }

                    var bytesRead = await source
                        .ReadAsync(window.Memory[bufferedLength..], cancellationToken)
                        .ConfigureAwait(false);

                    eof = bytesRead is 0;
                    bufferedLength += bytesRead;
                }

                if (bufferedLength is 0)
                {
                    yield break;
                }

                var chunkSize = FindChunkBoundary(window.Span[..bufferedLength]);

                yield return PooledBuffer.CopyOf(window.Span[..chunkSize]);

                window.Span[chunkSize..bufferedLength].CopyTo(window.Span);
                bufferedLength -= chunkSize;
            }
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>
    /// Replaces a full window with one of <see cref="ChunkMaxSize"/> bytes holding the same buffered
    /// bytes, wiping the old one.
    /// </summary>
    /// <param name="window">The full window.</param>
    /// <param name="bufferedLength">The number of bytes it holds.</param>
    /// <returns>The larger window.</returns>
    private static PooledBuffer Grow(PooledBuffer window, int bufferedLength)
    {
        var larger = PooledBuffer.Rent(ChunkMaxSize);
        window.Span[..bufferedLength].CopyTo(larger.Span);
        window.Dispose();

        return larger;
    }

    /// <summary>
    /// Locates the end of the next chunk with the FastCDC normalized rolling hash: the first
    /// <see cref="ChunkMinSize"/> bytes are skipped without hashing, <see cref="MaskSmall"/> governs
    /// the scan up to <see cref="ChunkTargetSize"/>, and <see cref="MaskLarge"/> governs it beyond.
    /// </summary>
    /// <param name="source">The buffered bytes to search for a cut point.</param>
    /// <returns>
    /// The chunk length in bytes, capped at <see cref="ChunkMaxSize"/> or at the available length
    /// when no cut point is found.
    /// </returns>
    private static int FindChunkBoundary(ReadOnlySpan<byte> source)
    {
        var remaining = source.Length;

        if (remaining <= ChunkMinSize)
        {
            return remaining;
        }

        var center = ChunkTargetSize;
        if (remaining > ChunkMaxSize)
        {
            remaining = ChunkMaxSize;
        }
        else if (remaining < center)
        {
            center = remaining;
        }

        var index = ChunkMinSize / 2;
        ulong hash = 0;

        while (index < center / 2)
        {
            var a = index * 2;

            hash = unchecked((hash << 2) + GearLs[source[a]]);
            if ((hash & MaskSmallShifted) == 0)
            {
                return a;
            }

            hash = unchecked(hash + Gear[source[a + 1]]);
            if ((hash & MaskSmall) == 0)
            {
                return a + 1;
            }

            index++;
        }

        while (index < remaining / 2)
        {
            var a = index * 2;

            hash = unchecked((hash << 2) + GearLs[source[a]]);
            if ((hash & MaskLargeShifted) == 0)
            {
                return a;
            }

            hash = unchecked(hash + Gear[source[a + 1]]);
            if ((hash & MaskLarge) == 0)
            {
                return a + 1;
            }

            index++;
        }

        return remaining;
    }

    /// <summary>
    /// Builds the pre-shifted lookup table held by <see cref="GearLs"/>.
    /// </summary>
    /// <returns>A table holding each <see cref="Gear"/> entry shifted left one bit.</returns>
    private static ulong[] CreateShiftedGearTable()
    {
        var shifted = new ulong[Gear.Length];

        for (var i = 0; i < shifted.Length; i++)
        {
            shifted[i] = Gear[i] << 1;
        }

        return shifted;
    }
}
