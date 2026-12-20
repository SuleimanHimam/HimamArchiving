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
    private static UpdateBrandingRequest Request(string? font, int? scale, int? heading = null) =>
        new("مؤسسة الاختبار", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, font, scale, heading);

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

    [Theory]
    [InlineData(120, true)]
    [InlineData(null, true)]
    [InlineData(1000, false)]
    public async Task The_sidebars_headings_have_a_size_of_their_own_from_a_list(int? heading, bool ok)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        await db.SaveChangesAsync();
        Assert.Equal(ok, await new BrandingController(db).Update(Request(null, null, heading), default) is OkObjectResult);
        Assert.Equal(ok ? heading : null, (await db.Institutions.AsNoTracking().SingleAsync()).RailGroupSize);
    }
}
