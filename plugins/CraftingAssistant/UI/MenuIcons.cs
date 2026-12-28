using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace CraftingAssistant.UI;

/// <summary>
/// Os ícones do menu, no mesmo traço dos ícones dos plugins (linha grossa, pontas redondas, uma cor só).
/// São desenhados em vetor, num quadro de 100 x 100: ficam nítidos em qualquer tamanho e seguem a cor de destaque.
/// </summary>
internal static class MenuIcons
{
    /// <summary>A cor precisa ser opaca: os traços se sobrepõem nas pontas.</summary>
    public static void Draw(ImDrawListPtr dl, Tab tab, Vector2 pos, float size, Vector4 color)
    {
        var pen = new Pen(dl, pos, size / 100, color.U32());
        switch (tab)
        {
            case Tab.Flow: Flow(pen); break;
            case Tab.Plan: Plan(pen); break;
            case Tab.Buy: Buy(pen); break;
            case Tab.Craft: Craft(pen); break;
            case Tab.Gil: Gil(pen); break;
            default: Settings(pen); break;
        }
    }

    // ciclo com um "play": do começo ao fim, sozinho
    static void Flow(Pen p)
    {
        p.Arc(50, 52, 38, -140, 160);
        p.Line(false, (21, 5), (21, 27), (43, 27));
        p.Line(true, (42, 38), (42, 66), (66, 52));
    }

    // prancheta com itens marcados
    static void Plan(Pen p)
    {
        p.Rect(16, 16, 84, 94, 10);
        p.Fill(34, 6, 66, 24, 6);
        p.Line(false, (30, 45), (37, 52), (48, 40));
        p.Line(false, (60, 47), (70, 47));
        p.Line(false, (30, 70), (37, 77), (48, 65));
        p.Line(false, (60, 72), (70, 72));
    }

    // carrinho
    static void Buy(Pen p)
    {
        p.Line(false, (4, 13), (18, 13), (31, 66), (81, 66), (93, 28), (22, 28));
        p.Circle(38, 85, 7);
        p.Circle(75, 85, 7);
    }

    // martelo
    static void Craft(Pen p)
    {
        const float a = 40 * MathF.PI / 180;
        (float, float) At(float x, float y) => (58 + x * MathF.Cos(a) - y * MathF.Sin(a), 42 + x * MathF.Sin(a) + y * MathF.Cos(a));
        p.Line(true, At(-36, -32), At(36, -32), At(36, 0), At(-36, 0));
        p.Line(false, At(0, 0), At(0, 66));
    }

    // duas moedas, a da frente com a marca do gil
    static void Gil(Pen p)
    {
        p.Circle(39, 60, 32);
        p.Line(true, (39, 45), (50, 60), (39, 75), (28, 60));
        p.Arc(64, 35, 30, -165, 62);
    }

    // engrenagem
    static void Settings(Pen p)
    {
        p.Circle(50, 50, 27);
        p.Circle(50, 50, 7);
        for (var i = 0; i < 8; i++)
        {
            var (s, c) = MathF.SinCos(i * MathF.PI / 4);
            p.Line(false, (50 + c * 30, 50 + s * 30), (50 + c * 44, 50 + s * 44));
        }
    }

    /// <summary>Traço com pontas e cantos redondos, em coordenadas de 0 a 100.</summary>
    readonly struct Pen(ImDrawListPtr dl, Vector2 origin, float k, uint color)
    {
        readonly float width = MathF.Max(1.5f, 8.5f * k);

        Vector2 At(float x, float y) => origin + new Vector2(x, y) * k;

        public void Line(bool closed, params (float X, float Y)[] points)
        {
            for (var i = 0; i < points.Length; i++)
            {
                var a = At(points[i].X, points[i].Y);
                dl.AddCircleFilled(a, width / 2, color);
                if (i == points.Length - 1 && !closed) break;
                var b = points[(i + 1) % points.Length];
                dl.AddLine(a, At(b.X, b.Y), color, width);
            }
        }

        public void Circle(float x, float y, float r) => dl.AddCircle(At(x, y), r * k, color, 0, width);
        public void Arc(float x, float y, float r, float from, float to) => Ellipse(x, y, r, r, from, to);
        public void Rect(float x0, float y0, float x1, float y1, float r) => dl.AddRect(At(x0, y0), At(x1, y1), color, r * k, ImDrawFlags.None, width);
        public void Fill(float x0, float y0, float x1, float y1, float r) => dl.AddRectFilled(At(x0, y0), At(x1, y1), color, r * k);

        public void Ellipse(float x, float y, float rx, float ry, float from, float to)
        {
            const int steps = 32;
            var points = new (float, float)[steps + 1];
            for (var i = 0; i <= steps; i++)
            {
                var (s, c) = MathF.SinCos((from + (to - from) * i / steps) * MathF.PI / 180);
                points[i] = (x + c * rx, y + s * ry);
            }
            Line(false, points);
        }
    }
}
