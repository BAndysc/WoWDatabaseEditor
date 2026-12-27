using System.Numerics;
using NUnit.Framework;
using TheMaths;
using WDE.MapRenderer.Managers.Weather;

namespace WDE.MapSpawns.Test;

public class WeatherCoverTests
{
    private const int All = WeatherCover.Size * WeatherCover.Size;

    [Test]
    public void EveryCellAroundIsLookedUpInTheEnd()
    {
        var cover = new WeatherCover();
        for (int i = 0; i < All / 8; ++i)
            cover.Update(new Vector3(-100, 50, 0), 8, (x, y) => x + y);

        Assert.That(cover.GetHeight(-99, 51), Is.EqualTo(-99 + 51));
        Assert.That(cover.GetHeight(-131, 21), Is.EqualTo(-131 + 21));
        Assert.That(cover.GetHeight(0, 0), Is.EqualTo(WeatherCover.Unknown));
    }

    [Test]
    public void WhatTheCameraLeftHidesNothingWhereItComes()
    {
        var cover = new WeatherCover();
        cover.Update(Vector3.Zero, All, (_, _) => 10);
        int asked = 0;
        // two cells further: the cells which came in share their slots with those which were left
        cover.Update(new Vector3(4, 0, 0), 1, (_, _) => { asked++; return 20; });

        Assert.That(asked, Is.EqualTo(1));
        Assert.That(cover.GetHeight(1, 1), Is.EqualTo(10));
        int known = 0;
        foreach (var height in cover.Heights)
            known += height != WeatherCover.Unknown ? 1 : 0;
        Assert.That(known, Is.EqualTo(All - 2 * WeatherCover.Size + 1));
    }
}
