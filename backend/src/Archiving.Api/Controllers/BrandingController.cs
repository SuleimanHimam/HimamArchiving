using Archiving.Api.Authorization;
using Archiving.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Api.Controllers;

public sealed record BrandingDto(
    string  NameAr,
    string? NameEn,
    string? Code,
    string? Address,
    string? Phone,
    string? Email,
    string? LogoBase64,
    string? ColorPrimary,
    string? ColorAccent,
    string? ColorSeal,
    string? ColorBg,
    string? ColorRailBg,
    string? ColorRailText,
    string? ColorRailAccent,
    string? ColorNavBg,
    string? ColorNavText,
    string? ColorLoginBg,
    string? ColorLoginAccent,
    string? FontFamily = null,
    int?    FontScale = null,
    int?    RailGroupSize = null);

public sealed record UpdateBrandingRequest(
    string  NameAr,
    string? NameEn,
    string? Code,
    string? Address,
    string? Phone,
    string? Email,
    string? LogoBase64,
    string? ColorPrimary,
    string? ColorAccent,
    string? ColorSeal,
    string? ColorBg,
    string? ColorRailBg,
    string? ColorRailText,
    string? ColorRailAccent,
    string? ColorNavBg,
    string? ColorNavText,
    string? ColorLoginBg,
    string? ColorLoginAccent,
    string? FontFamily = null,
    int?    FontScale = null,
    int?    RailGroupSize = null);

/// <summary>The interface fonts and sizes an institution may choose. Keys, never CSS: the client writes what they
/// stand for into its style sheet.</summary>
public static class BrandingFonts
{
    public static readonly string[] Families = ["plex", "noto", "tahoma"];
    public static readonly int[] Scales = [90, 110, 125];
    public static readonly int[] RailGroupSizes = [85, 120, 140];
}

[ApiController]
[Route("api/branding")]
public sealed class BrandingController(AppDbContext db) : ControllerBase
{
    /// <summary>Hex colours only — these values are written straight into CSS custom properties on
    /// the client, so anything else would be a style-injection vector.</summary>
    private static bool IsHex(string? v) =>
        v is null || System.Text.RegularExpressions.Regex.IsMatch(v, "^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$");

    private static BrandingDto ToDto(Archiving.Domain.Entities.Institution inst) => new(
        inst.Name, inst.NameEn, inst.Code, inst.Address, inst.Phone, inst.Email,
        inst.LogoBase64, inst.ColorPrimary, inst.ColorAccent, inst.ColorSeal, inst.ColorBg,
        inst.ColorRailBg, inst.ColorRailText, inst.ColorRailAccent,
        inst.ColorNavBg, inst.ColorNavText, inst.ColorLoginBg, inst.ColorLoginAccent,
        inst.FontFamily, inst.FontScale, inst.RailGroupSize);

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var inst = await db.Institutions.FirstOrDefaultAsync(ct);
        if (inst is null)
            return Ok(new BrandingDto("", null, null, null, null, null, null, null, null, null, null,
                                      null, null, null, null, null, null, null));

        return Ok(ToDto(inst));
    }

    [HttpPut]
    [Authorize]
    [HasPermission("Organization.Edit")]
    public async Task<IActionResult> Update([FromBody] UpdateBrandingRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.NameAr))
            return BadRequest(new { error = "اسم المؤسسة مطلوب" });

        if (!string.IsNullOrWhiteSpace(req.Email) && !req.Email.Contains('@'))
            return BadRequest(new { error = "البريد الإلكتروني غير صالح" });

        string?[] colors =
        [
            req.ColorPrimary, req.ColorAccent, req.ColorSeal, req.ColorBg,
            req.ColorRailBg, req.ColorRailText, req.ColorRailAccent,
            req.ColorNavBg, req.ColorNavText, req.ColorLoginBg, req.ColorLoginAccent,
        ];
        if (colors.Any(c => !IsHex(c)))
            return BadRequest(new { error = "قيمة لون غير صالحة — استخدم صيغة hex مثل #1A1A2E" });

        if (req.FontFamily is { } font && !BrandingFonts.Families.Contains(font))
            return BadRequest(new { error = "نوع الخط غير صالح" });
        if (req.FontScale is { } scale && !BrandingFonts.Scales.Contains(scale))
            return BadRequest(new { error = "حجم الخط غير صالح" });
        if (req.RailGroupSize is { } heading && !BrandingFonts.RailGroupSizes.Contains(heading))
            return BadRequest(new { error = "حجم عناوين القائمة غير صالح" });

        var inst = await db.Institutions.FirstOrDefaultAsync(ct);
        if (inst is null)
            return NotFound(new { error = "لا توجد مؤسسة مسجّلة في النظام" });

        inst.Name         = req.NameAr.Trim();
        inst.NameEn       = req.NameEn?.Trim();
        inst.Code         = req.Code?.Trim();
        inst.Address      = req.Address?.Trim();
        inst.Phone        = req.Phone?.Trim();
        inst.Email        = req.Email?.Trim();
        inst.LogoBase64   = req.LogoBase64;
        inst.ColorPrimary = req.ColorPrimary;
        inst.ColorAccent  = req.ColorAccent;
        inst.ColorSeal    = req.ColorSeal;
        inst.ColorBg      = req.ColorBg;
        inst.ColorRailBg     = req.ColorRailBg;
        inst.ColorRailText   = req.ColorRailText;
        inst.ColorRailAccent = req.ColorRailAccent;
        inst.ColorNavBg      = req.ColorNavBg;
        inst.ColorNavText    = req.ColorNavText;
        inst.ColorLoginBg     = req.ColorLoginBg;
        inst.ColorLoginAccent = req.ColorLoginAccent;
        inst.FontFamily = req.FontFamily;
        inst.FontScale  = req.FontScale;
        inst.RailGroupSize = req.RailGroupSize;
        await db.SaveChangesAsync(ct);

        return Ok(ToDto(inst));
    }
}
