using System;
using TizenAmbilight;

static class SpringModeTests
{
    static void Check(bool ok, string m) { if (!ok) throw new Exception(m); }
    public static void Run()
    {
        var std = ModeProfile.Resolve("standard", "video_plane");
        Check(std.Name == "standard" && std.Stiffness == 150 && std.Damping == 26 && std.Sigma == 0.015 && std.Hz == 50, "standard");
        var film = ModeProfile.Resolve("film", "video_plane");
        Check(film.Stiffness == 60 && film.Damping == 16 && film.Sigma == 0.030 && film.Hz == 50, "film");
        var game = ModeProfile.Resolve("game", "ppi");
        Check(game.Stiffness == 400 && game.Damping == 40 && game.Sigma == 0.005 && game.Hz == 60, "game");
        Check(ModeProfile.Resolve("auto", "ppi").Name == "film", "auto + DRM = film");
        Check(ModeProfile.Resolve("auto", "video_plane").Name == "standard", "auto + plane = standard");
        Check(ModeProfile.Resolve("bogus", "ppi").Name == "standard", "unknown = standard");

        // step response at 150/26, 50 Hz: no overshoot > 1 %, 95 % within 0.35 s, snaps
        var s = new SpringState(1);
        s.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f }); s.Step(20, 150, 26, 0f);
        s.SetTarget(new float[] { 0.5f }, new float[] { 0.5f }, new float[] { 0.5f });
        double t = 0, t95 = -1; float max = 0; var r8 = new byte[1]; var g8 = new byte[1]; var b8 = new byte[1];
        bool moving = true;
        for (int i = 0; i < 200 && moving; i++)
        {
            moving = s.Step(20, 150, 26, 0f); t += 20; s.Render(r8, g8, b8);
            float v = r8[0] / 255f; if (v > max) max = v;
            if (t95 < 0 && v >= 0.95f * 0.5f) t95 = t;
        }
        Check(max <= 0.5f + 1f / 255f, "no overshoot above the target");
        Check(t95 > 0 && t95 <= 500, "95 % within 500 ms, was " + t95);
        Check(!moving, "spring snaps and stops");
        Check(r8[0] == 128 || r8[0] == 127, "ends at target (127 or 128: hysteresis may hold the last sent value), was " + r8[0]);
        // underdamped sanity: the overshoot check must be able to fail
        var u = new SpringState(1);
        u.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f }); u.Step(20, 400, 4, 0f);
        u.SetTarget(new float[] { 0.5f }, new float[] { 0.5f }, new float[] { 0.5f });
        float umax = 0;
        for (int i = 0; i < 100; i++) { u.Step(20, 400, 4, 0f); u.Render(r8, g8, b8); float uv = r8[0] / 255f; if (uv > umax) umax = uv; }
        Check(umax > 0.5f + 1f / 255f, "underdamped spring must overshoot, max " + umax);
        // a target above 1 must not keep the spring moving
        var o = new SpringState(1);
        o.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f }); o.Step(20, 150, 26, 0f);
        o.SetTarget(new float[] { 1.5f }, new float[] { 1.5f }, new float[] { 1.5f });
        bool omoving = true;
        for (int i = 0; i < 100 && omoving; i++) omoving = o.Step(20, 150, 26, 0f);
        o.Render(r8, g8, b8);
        Check(!omoving && r8[0] == 255, "target above 1 settles at 255");
        // backlight clamp
        var c = new SpringState(1);
        c.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f });
        for (int i = 0; i < 50; i++) c.Step(20, 150, 26, 0.1f);
        c.Render(r8, g8, b8); Check(r8[0] == 26, "clamped at backlight 0.1 -> 26");
        // long ticks: sub-stepping keeps the spring stable (game 400/40 @100 ms, standard 150/26 @65 ms)
        foreach (var cs in new[] { new[] { 400.0, 40.0, 100.0 }, new[] { 150.0, 26.0, 65.0 } })
        {
            var l = new SpringState(1);
            l.SetTarget(new float[] { 0f }, new float[] { 0f }, new float[] { 0f }); l.Step(20, cs[0], cs[1], 0f);
            l.SetTarget(new float[] { 0.5f }, new float[] { 0.5f }, new float[] { 0.5f });
            int cap = (int)Math.Round((0.5 + 1.0 / 255) * 255), lmax = 0; bool lmoving = true;
            for (int i = 0; i < 200 && lmoving; i++)
            {
                lmoving = l.Step(cs[2], cs[0], cs[1], 0f); l.Render(r8, g8, b8); if (r8[0] > lmax) lmax = r8[0];
            }
            Check(lmax <= cap, "long tick " + cs[2] + " ms overshoots: " + lmax + " > " + cap);
            Check(!lmoving, "long tick " + cs[2] + " ms settles");
        }
        // anti-flicker: a change of 0.3/255 is not sent, a change of 2/255 is
        var a = new SpringState(1);
        a.SetTarget(new float[] { 0.5f }, new float[] { 0.5f }, new float[] { 0.5f });
        for (int i = 0; i < 100; i++) a.Step(20, 150, 26, 0f);
        a.Render(r8, g8, b8); byte before = r8[0];
        a.SetTarget(new float[] { 0.5f + 0.3f / 255f }, new float[] { 0.5f }, new float[] { 0.5f });
        for (int i = 0; i < 100; i++) a.Step(20, 150, 26, 0f);
        a.Render(r8, g8, b8); Check(r8[0] == before, "sub-half-step change held");
        a.SetTarget(new float[] { 0.5f + 2f / 255f }, new float[] { 0.5f }, new float[] { 0.5f });
        for (int i = 0; i < 100; i++) a.Step(20, 150, 26, 0f);
        a.Render(r8, g8, b8); Check(r8[0] != before, "two-step change sent");
        Console.WriteLine("PASS: spring and modes");
    }
}
