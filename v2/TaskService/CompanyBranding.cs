using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskService.Database;

namespace TaskService;

public static partial class Endpoints
{
    private static void MapCompanyBranding(RouteGroupBuilder group)
    {
        group.MapPost("/companies/{slug}/logo", ChangeCompanyLogo)
            .WithMetadata(new RequestSizeLimitAttribute(176000)).RequireRateLimiting("logo-upload");
    }

    private static Task<IResult> ChangeCompanyLogo(string slug, LogoCommand command, HttpContext http,
        IConfiguration config, InvoiceScanner scanner, CancellationToken ct) =>
        command switch
        {
            { Action: "publish", Content: not null } => ApplyCompany(http, config, slug,
                new("logo_publish", null, null, null, Logo: command.Content), ct, scanner),
            { Action: "remove", Content: null } => ApplyCompany(http, config, slug,
                new("logo_remove", null, null, null), ct),
            _ => Task.FromResult(ApiProblem.Error(422, "invalid_logo_action", "Wähle Hochladen oder Entfernen."))
        };

    private static async Task<IResult> DownloadCompanyLogo(ServiceDb db, string slug, int version, CancellationToken ct)
    {
        if (await FindTenant(db, slug, ct) is not { } tenant || tenant.LogoVersion != version)
            return ApiProblem.NotFound();
        await using var tx = await db.ForTenant(tenant.Id, ct);
        var logo = await db.Set<CompanyLogo>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenant.Id && x.Version == version, ct);
        if (logo is null) return ApiProblem.NotFound();
        return CryptographicOperations.FixedTimeEquals(logo.Checksum, SHA256.HashData(logo.Content))
            ? Results.File(logo.Content, "image/png")
            : ApiProblem.Error(503, "logo_unavailable", "Das Firmenlogo ist vorübergehend nicht verfügbar.");
    }

    private static async Task<IResult?> PublishCompanyLogo(ServiceDb db, Tenant tenant, string encoded, InvoiceScanner scanner,
        CancellationToken ct)
    {
        var (content, error) = await CheckCompanyLogo(encoded, scanner, ct);
        if (error is not null) return error;
        await ScopePlatformTenant(db, tenant.Id, ct);
        var version = tenant.Revision + 1;
        db.Add(new CompanyLogo(tenant.Id, version, SHA256.HashData(content!), content!));
        await db.SaveChangesAsync(ct);
        tenant.LogoVersion = version;
        return null;
    }

    private static async Task<(byte[]? Content, IResult? Error)> CheckCompanyLogo(string encoded, InvoiceScanner scanner,
        CancellationToken ct)
    {
        if (encoded.Length is < 60 or > 174764)
            return (null, InvalidLogo());
        var bytes = new byte[131072];
        if (!Convert.TryFromBase64String(encoded, bytes, out var length) ||
            !ValidLogo(bytes.AsSpan(0, length)))
            return (null, InvalidLogo());
        var content = bytes[..length];
        try
        {
            if (!await scanner.IsClean(content, ct))
                return (null, InvalidLogo());
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, ApiProblem.Error(503, "logo_scan_unavailable", "Die Dateiprüfung ist vorübergehend nicht verfügbar."));
        }
        return (content, null);
    }

    private static IResult InvalidLogo() =>
        ApiProblem.Error(422, "invalid_company_logo", "Wähle ein gültiges PNG-Logo mit höchstens 512 × 512 Pixeln und 128 KiB.");

    private static bool ValidLogo(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 45 or > 131072 ||
            !bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) != 13 || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]) is < 1 or > 512 ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]) is < 1 or > 512 ||
            bytes[26] != 0 || bytes[27] != 0 || bytes[28] > 1 || !ChunkChecksum(bytes.Slice(8, 25)))
            return false;
        var depth = bytes[24];
        var color = bytes[25];
        var validDepth = color switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16,
            3 => depth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => depth is 8 or 16,
            _ => false
        };
        if (!validDepth) return false;

        var pixels = false;
        var palette = false;
        var closedData = false;
        var remaining = bytes[33..];
        while (remaining.Length >= 12)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(remaining);
            if (size > remaining.Length - 12) return false;
            var kind = remaining.Slice(4, 4);
            var length = (int)size + 12;
            if (!ChunkChecksum(remaining[..length])) return false;
            if (kind.SequenceEqual("IEND"u8)) return size == 0 && pixels && remaining.Length == length;
            if (kind.SequenceEqual("IDAT"u8))
            {
                if (closedData || color == 3 && !palette) return false;
                pixels |= size > 0;
            }
            else
            {
                closedData |= pixels;
                if (kind.SequenceEqual("PLTE"u8))
                {
                    if (palette || pixels || color is 0 or 4 || size is < 3 or > 768 || size % 3 != 0 ||
                        color == 3 && size / 3 > 1 << depth)
                        return false;
                    palette = true;
                }
                else if (kind[0] is < (byte)'a' or > (byte)'z' ||
                    kind.SequenceEqual("acTL"u8) || kind.SequenceEqual("fcTL"u8) || kind.SequenceEqual("fdAT"u8))
                    return false;
            }
            remaining = remaining[length..];
        }
        return false;
    }

    private static bool ChunkChecksum(ReadOnlySpan<byte> chunk)
    {
        var crc = uint.MaxValue;
        foreach (var value in chunk[4..^4])
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
        }
        return ~crc == BinaryPrimitives.ReadUInt32BigEndian(chunk[^4..]);
    }
}

public sealed record LogoCommand(string Action, string? Content);
