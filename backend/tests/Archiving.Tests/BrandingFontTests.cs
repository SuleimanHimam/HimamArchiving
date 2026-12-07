using Archiving.Api.Controllers;
using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>The interface font is one of a list, never free text: it ends in every user's style sheet.</summary>
public sealed class BrandingFontTests
{
    private static UpdateBrandingRequest Request(string? font, int? scale) =>
        new("مؤسسة الاختبار", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, font, scale);

    [Theory]
    [InlineData("noto", 110, true)]
    [InlineData(null, null, true)]
    [InlineData("\"x\"; background: url(//evil)", null, false)]
    [InlineData("Noto", null, false)]
    [InlineData(null, 500, false)]
    public async Task Only_a_listed_font_and_size_are_saved(string? font, int? scale, bool ok)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        await db.SaveChangesAsync();

        var result = await new BrandingController(db).Update(Request(font, scale), default);

        Assert.Equal(ok, result is OkObjectResult);
        var saved = await db.Institutions.AsNoTracking().SingleAsync();
        Assert.Equal(ok ? (font, scale) : (null, null), (saved.FontFamily, saved.FontScale));
    }
}
