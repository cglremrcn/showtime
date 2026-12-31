// Shadows, blur and masks of an SVG. These are made of pixels, laid out like the drawing and as fine as it is
// ever shown; everything else stays lines.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

partial class Svg
{
    /// A part of the drawing and how many pixels a unit takes there.
    class Field { public Rect Area; public double Scale; public int Width, Height; }

    /// Red, green, blue and opacity as floats; the colors are multiplied by the opacity.
    class Layer
    {
        public readonly int Width, Height;
        public readonly float[] Data;
        public Layer(int width, int height) { Width = width; Height = height; Data = new float[width * height * 4]; }
        public bool Uses(int channel)
        {
            for (int i = channel; i < Data.Length; i += 4) if (Data[i] != 0) return true;
            return false;
        }
    }

    const int LargestLayer = 2000, Steps = 16384;
    static readonly float[] ToLight = Curve(v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));
    static readonly float[] FromLight = Curve(v => v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055);

    static float[] Curve(Func<double, double> value) { return Enumerable.Range(0, Steps + 1).Select(i => (float)value((double)i / Steps)).ToArray(); }
    static float Look(float[] curve, float value) { return curve[value <= 0 ? 0 : value >= 1 ? Steps : (int)(value * Steps + 0.5f)]; }

    /// Without its outlines, as effects measure it.
    static Rect BoxOf(Drawing drawing)
    {
        var shape = drawing as GeometryDrawing;
        if (shape != null) return shape.Geometry == null ? Rect.Empty : shape.Geometry.Bounds;
        var group = drawing as DrawingGroup;
        if (group == null) return drawing.Bounds;
        var box = Rect.Empty;
        foreach (var child in group.Children) box.Union(BoxOf(child));
        return box.IsEmpty || group.Transform == null ? box : group.Transform.TransformBounds(box);
    }

    /// What an effect covers: fractions of the shape's box, unless it says otherwise.
    Rect AreaOf(Node effect, string units, Rect box, string from, string size)
    {
        bool inBox = Get(effect, units) != "userSpaceOnUse";
        Func<string, string, double, double> read = (name, otherwise, whole) => Length(Get(effect, name) ?? otherwise, inBox ? 1 : whole, 16);
        double x = read("x", from, view.Width), y = read("y", from, view.Height);
        double width = Math.Max(0, read("width", size, view.Width)), height = Math.Max(0, read("height", size, view.Height));
        return inBox ? new Rect(box.X + x * box.Width, box.Y + y * box.Height, width * box.Width, height * box.Height) : new Rect(x, y, width, height);
    }

    Field FieldOf(Rect area, double finest = double.MaxValue)
    {
        double scale = Math.Min(Math.Min(pixels, finest), LargestLayer / Math.Max(area.Width, area.Height));
        return new Field { Area = area, Scale = scale, Width = Math.Max(1, (int)Math.Ceiling(area.Width * scale)), Height = Math.Max(1, (int)Math.Ceiling(area.Height * scale)) };
    }

    static byte[] Rasterize(Drawing drawing, Field field)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new MatrixTransform(field.Scale, 0, 0, field.Scale, -field.Area.X * field.Scale, -field.Area.Y * field.Scale));
            context.DrawDrawing(drawing);
        }
        var bitmap = new RenderTargetBitmap(field.Width, field.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var bytes = new byte[field.Width * field.Height * 4];
        bitmap.CopyPixels(bytes, field.Width * 4, 0);
        return bytes;
    }

    static BitmapSource Picture(byte[] bytes, Field field) { return BitmapSource.Create(field.Width, field.Height, 96, 96, PixelFormats.Pbgra32, null, bytes, field.Width * 4); }

    static Rect Covered(Field field) { return new Rect(field.Area.X, field.Area.Y, field.Width / field.Scale, field.Height / field.Scale); }

    /// How bright the mask is somewhere says how much of the shape shows there.
    Brush Mask(string link, Rect box)
    {
        var mask = Make(Linked(link), root);
        var area = AreaOf(mask, "maskUnits", box, "-10%", "120%");
        if (area.IsEmpty || area.Width == 0 || area.Height == 0) return Brushes.Transparent;
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            if (Get(mask, "maskContentUnits") == "objectBoundingBox") context.PushTransform(new MatrixTransform(box.Width, 0, 0, box.Height, box.X, box.Y));
            foreach (var child in mask.Element.Elements()) Draw(child, mask, context);
        }
        var field = FieldOf(area);
        var bytes = Rasterize(drawing, field);
        bool byOpacity = Get(mask, "mask-type") == "alpha";
        for (int i = 0; i < bytes.Length; i += 4)
        {
            if (!byOpacity) bytes[i + 3] = (byte)(0.0722 * bytes[i] + 0.7152 * bytes[i + 1] + 0.2126 * bytes[i + 2] + 0.5);
            bytes[i] = bytes[i + 1] = bytes[i + 2] = 0;
        }
        return new ImageBrush(Picture(bytes, field)) { ViewportUnits = BrushMappingMode.Absolute, Viewport = Covered(field), Stretch = Stretch.Fill };
    }

    void DrawFiltered(string link, DrawingGroup graphic, Rect box, DrawingContext context)
    {
        if (box.IsEmpty) return;
        var filter = Make(link.StartsWith("url(") ? Linked(link) : FilterFrom(link, box), root);
        var area = AreaOf(filter, "filterUnits", box, "-10%", "120%");
        if (area.IsEmpty || area.Width == 0 || area.Height == 0) return;
        if (Get(filter, "primitiveUnits") == "objectBoundingBox") throw new NotSupportedException("primitiveUnits");
        var steps = filter.Element.Elements().Where(e => e.Name.LocalName.StartsWith("fe")).Select(e => Make(e, filter)).ToList();
        if (steps.Count == 0) return;

        // Mostly the shape itself lies on top of its shadow. Then it is drawn as lines, not as pixels.
        var last = steps.Last();
        var merged = last.Element.Elements().Where(e => e.Name.LocalName == "feMergeNode").ToList();
        string top = last.Kind == "feMerge" ? merged.Count == 0 ? null : Get(Make(merged.Last(), last), "in") : Get(last, "in") ?? (steps.Count == 1 ? "SourceGraphic" : null);
        bool onTop = top == "SourceGraphic" && (last.Kind == "feMerge" || last.Kind == "feDropShadow"
            || (last.Kind == "feBlend" && (Get(last, "mode") ?? "normal") == "normal") || (last.Kind == "feComposite" && (Get(last, "operator") ?? "over") == "over"));

        var field = FieldOf(area, FinestNeeded(steps, onTop));
        var source = Rasterize(graphic, field);
        var known = new Dictionary<string, Layer>();
        Layer latest = null;
        bool light = true;
        foreach (var step in steps)
        {
            // Colors are mixed as light unless the filter asks for the numbers they are written in.
            bool asLight = Inherit(step, "color-interpolation-filters", "linearRGB") != "sRGB";
            if (step != steps[0] && asLight != light) throw new NotSupportedException("color-interpolation-filters");
            light = asLight;
            if (new[] { "x", "y", "width", "height" }.Any(name => Get(step, name) != null)) throw new NotSupportedException("filter step area");
            Func<string, Layer> input = name =>
            {
                Layer layer;
                if (name == null && latest != null) return latest;
                name = name ?? "SourceGraphic";
                if (known.TryGetValue(name, out layer)) return layer;
                if (name != "SourceGraphic" && name != "SourceAlpha") throw new NotSupportedException(name);
                return known[name] = Read(source, field, light, name == "SourceAlpha");
            };
            latest = TakeStep(step, input, field.Scale, light, onTop && step == last);
            string result = Get(step, "result");
            if (result != null) known[result] = latest;
        }
        var picture = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        picture.Children.Add(new ImageDrawing(Picture(Write(latest, light), field), Covered(field)));
        context.DrawDrawing(picture);
        if (!onTop) return;
        context.PushClip(new RectangleGeometry(area));
        context.DrawDrawing(graphic);
        context.Pop();
    }

    /// A shadow has no fine detail. When all that is left at the end went through a blur, a few pixels for its
    /// width are enough, and a wide one costs no more than a narrow one.
    double FinestNeeded(List<Node> steps, bool onTop)
    {
        const double PixelsPerBlur = 7;
        double narrowest = double.MaxValue;
        var sharp = new HashSet<string> { "SourceGraphic", "SourceAlpha" };
        bool latest = true;
        foreach (var step in steps)
        {
            bool last = onTop && step == steps.Last();
            var names = step.Kind == "feMerge"
                ? step.Element.Elements().Where(e => e.Name.LocalName == "feMergeNode").Select(e => Get(Make(e, step), "in")).ToList()
                : step.Kind == "feBlend" || step.Kind == "feComposite" ? new List<string> { Get(step, "in"), Get(step, "in2") } : new List<string> { Get(step, "in") };
            // What lies on top is not made of pixels.
            if (last && step.Kind == "feMerge") names.RemoveAt(names.Count - 1);
            else if (last && step.Kind != "feDropShadow") names.RemoveAt(0);
            bool any = names.Any(name => name == null ? latest : sharp.Contains(name));
            bool blurs = step.Kind == "feGaussianBlur" || (step.Kind == "feDropShadow" && last);
            double width = blurs ? Numbers(Get(step, "stdDeviation") ?? (step.Kind == "feDropShadow" ? "2" : "0")).DefaultIfEmpty(0).Min() : 0;
            if (blurs && any && width > 0) narrowest = Math.Min(narrowest, width);
            latest = step.Kind != "feFlood" && any && !(blurs && width > 0);
            string result = Get(step, "result");
            if (result != null && latest) sharp.Add(result);
            else if (result != null) sharp.Remove(result);
        }
        return latest || narrowest == double.MaxValue ? double.MaxValue : PixelsPerBlur / narrowest;
    }

    /// `blur(4px)` and `drop-shadow(0 2px 4px #0006)`, written as the filter they stand for.
    static XElement FilterFrom(string functions, Rect box)
    {
        var steps = new List<XElement>();
        double reach = 0;
        foreach (Match match in Regex.Matches(functions, @"([\w-]+)\(((?:[^()]|\([^()]*\))*)\)"))
        {
            string name = match.Groups[1].Value, inside = match.Groups[2].Value.Trim();
            if (name != "blur" && name != "drop-shadow") throw new NotSupportedException(name);
            var color = Regex.Match(inside, @"#\w+|[a-zA-Z]+\([^()]*\)|(?<![\w.])[a-zA-Z]+");
            var n = Numbers(color.Success ? inside.Remove(color.Index, color.Length) : inside);
            double blur = name == "blur" ? n.FirstOrDefault() : n.Length > 2 ? n[2] : 0;
            var step = new XElement(name == "blur" ? "feGaussianBlur" : "feDropShadow", new XAttribute("stdDeviation", blur));
            if (name == "drop-shadow") step.Add(new XAttribute("dx", n[0]), new XAttribute("dy", n[1]), new XAttribute("flood-color", color.Success ? color.Value : "black"));
            reach += 3 * blur + (name == "blur" ? 0 : Math.Max(Math.Abs(n[0]), Math.Abs(n[1])));
            steps.Add(step);
        }
        box.Inflate(reach + box.Width * 0.1 + 4, reach + box.Height * 0.1 + 4);
        return new XElement("filter", new XAttribute("color-interpolation-filters", "sRGB"), new XAttribute("filterUnits", "userSpaceOnUse"),
            new XAttribute("x", box.X), new XAttribute("y", box.Y), new XAttribute("width", box.Width), new XAttribute("height", box.Height), steps);
    }

    static Layer Read(byte[] bytes, Field field, bool light, bool opacityOnly)
    {
        var layer = new Layer(field.Width, field.Height);
        for (int i = 0; i < bytes.Length; i += 4)
        {
            if (bytes[i + 3] == 0) continue;
            float opacity = layer.Data[i + 3] = bytes[i + 3] / 255f;
            for (int c = 0; c < 3 && !opacityOnly; c++)
                layer.Data[i + c] = light ? Look(ToLight, bytes[i + 2 - c] / (float)bytes[i + 3]) * opacity : bytes[i + 2 - c] / 255f;
        }
        return layer;
    }

    static byte[] Write(Layer layer, bool light)
    {
        var bytes = new byte[layer.Data.Length];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            float opacity = Math.Min(1, layer.Data[i + 3]);
            if (opacity <= 0) continue;
            bytes[i + 3] = (byte)(opacity * 255 + 0.5f);
            for (int c = 0; c < 3; c++)
            {
                float color = layer.Data[i + c] / opacity;
                bytes[i + 2 - c] = (byte)(Math.Max(0, Math.Min(1, light ? Look(FromLight, color) : color)) * opacity * 255 + 0.5f);
            }
        }
        return bytes;
    }

    // --- the steps of a filter

    Layer TakeStep(Node step, Func<string, Layer> input, double scale, bool light, bool withoutTop)
    {
        Func<string, double, double> number = (name, otherwise) => { var n = Numbers(Get(step, name)); return n.Length == 0 ? otherwise : n[0]; };
        switch (step.Kind)
        {
            case "feGaussianBlur": return Blur(input(Get(step, "in")), step, scale);
            case "feOffset": return Shift(input(Get(step, "in")), number("dx", 0) * scale, number("dy", 0) * scale);
            case "feFlood": return Flood(input("SourceAlpha"), step, light);
            case "feMerge":
                var parts = step.Element.Elements().Where(e => e.Name.LocalName == "feMergeNode").Select(e => Get(Make(e, step), "in")).ToList();
                if (withoutTop) parts.RemoveAt(parts.Count - 1);
                var all = new Layer(input("SourceAlpha").Width, input("SourceAlpha").Height);
                foreach (var part in parts) all = Mix(input(part), all, (a, b, over, under) => a + b * (1 - over));
                return all;
            case "feDropShadow":
                var graphic = input(Get(step, "in"));
                var shadow = Shift(Blur(OpacityOf(graphic), step, scale), number("dx", 2) * scale, number("dy", 2) * scale);
                shadow = Mix(Flood(graphic, step, light), shadow, (a, b, over, under) => a * under);
                return withoutTop ? shadow : Mix(graphic, shadow, (a, b, over, under) => a + b * (1 - over));
            case "feBlend": case "feComposite":
                if (withoutTop) return input(Get(step, "in2"));
                return Mix(input(Get(step, "in")), input(Get(step, "in2")), HowToMix(step, number));
            case "feColorMatrix": return Recolor(input(Get(step, "in")), ColorMatrix(step));
            case "feComponentTransfer": return Transfer(input(Get(step, "in")), step);
            default: throw new NotSupportedException(step.Kind);
        }
    }

    delegate float MixRule(float a, float b, float opacityOfA, float opacityOfB);

    MixRule HowToMix(Node step, Func<string, double, double> number)
    {
        string name = step.Kind == "feBlend" ? Get(step, "mode") ?? "normal" : Get(step, "operator") ?? "over";
        switch (name)
        {
            case "normal": case "over": return (a, b, over, under) => a + b * (1 - over);
            case "multiply": return (a, b, over, under) => (1 - over) * b + (1 - under) * a + a * b;
            case "screen": return (a, b, over, under) => a + b - a * b;
            case "darken": return (a, b, over, under) => Math.Min((1 - over) * b + a, (1 - under) * a + b);
            case "lighten": return (a, b, over, under) => Math.Max((1 - over) * b + a, (1 - under) * a + b);
            case "in": return (a, b, over, under) => a * under;
            case "out": return (a, b, over, under) => a * (1 - under);
            case "atop": return (a, b, over, under) => a * under + b * (1 - over);
            case "xor": return (a, b, over, under) => a * (1 - under) + b * (1 - over);
            case "arithmetic":
                float k1 = (float)number("k1", 0), k2 = (float)number("k2", 0), k3 = (float)number("k3", 0), k4 = (float)number("k4", 0);
                return (a, b, over, under) => Math.Max(0, Math.Min(1, k1 * a * b + k2 * a + k3 * b + k4));
            default: throw new NotSupportedException(name);
        }
    }

    static Layer Mix(Layer a, Layer b, MixRule rule)
    {
        var result = new Layer(a.Width, a.Height);
        for (int i = 0; i < result.Data.Length; i += 4)
        {
            float over = a.Data[i + 3], under = b.Data[i + 3];
            if (over == 0 && under == 0) continue;
            float opacity = result.Data[i + 3] = rule(over, under, over, under);
            for (int c = 0; c < 3; c++) result.Data[i + c] = Math.Min(opacity, rule(a.Data[i + c], b.Data[i + c], over, under));
        }
        return result;
    }

    static Layer OpacityOf(Layer source)
    {
        var result = new Layer(source.Width, source.Height);
        for (int i = 3; i < source.Data.Length; i += 4) result.Data[i] = source.Data[i];
        return result;
    }

    Layer Flood(Layer like, Node step, bool light)
    {
        var color = ReadColor(step, Inherit(step, "flood-color", "black"));
        float opacity = (float)(color.A / 255.0 * Length(Inherit(step, "flood-opacity", "1"), 1, 1));
        var values = new[] { color.R, color.G, color.B }.Select(v => (light ? Look(ToLight, v / 255f) : v / 255f) * opacity).Concat(new[] { opacity }).ToArray();
        var result = new Layer(like.Width, like.Height);
        for (int i = 0; i < result.Data.Length; i++) result.Data[i] = values[i & 3];
        return result;
    }

    static Layer Shift(Layer source, double x, double y)
    {
        var result = new Layer(source.Width, source.Height);
        int dx = (int)Math.Round(x), dy = (int)Math.Round(y), width = source.Width - Math.Abs(dx);
        for (int row = Math.Max(0, dy); row < Math.Min(source.Height, source.Height + dy) && width > 0; row++)
            Array.Copy(source.Data, ((row - dy) * source.Width + Math.Max(0, -dx)) * 4, result.Data, (row * source.Width + Math.Max(0, dx)) * 4, width * 4);
        return result;
    }

    Layer Blur(Layer source, Node step, double scale)
    {
        var n = Numbers(Get(step, "stdDeviation"));
        double x = n.Length == 0 ? step.Kind == "feDropShadow" ? 2 : 0 : n[0], y = n.Length > 1 ? n[1] : x;
        var result = new Layer(source.Width, source.Height);
        Array.Copy(source.Data, result.Data, source.Data.Length);
        for (int c = 0; c < 4; c++)
        {
            if (!result.Uses(c)) continue;
            if (x > 0) for (int row = 0; row < result.Height; row++) Smooth(result.Data, row * result.Width * 4 + c, 4, result.Width, x * scale);
            if (y > 0) for (int column = 0; column < result.Width; column++) Smooth(result.Data, column * 4 + c, result.Width * 4, result.Height, y * scale);
        }
        return result;
    }

    /// A bell curve; for wide ones three moving averages, which come to the same and take no longer for a wider blur.
    static void Smooth(float[] data, int start, int step, int count, double sigma)
    {
        float[] line = new float[count], other = new float[count];
        for (int i = 0; i < count; i++) line[i] = data[start + i * step];
        if (sigma < 2)
        {
            int radius = (int)Math.Ceiling(3 * sigma);
            var weights = Enumerable.Range(-radius, 2 * radius + 1).Select(i => (float)Math.Exp(-i * i / (2 * sigma * sigma))).ToArray();
            float total = weights.Sum();
            for (int i = 0; i < count; i++)
            {
                float sum = 0;
                for (int k = Math.Max(-radius, -i); k <= Math.Min(radius, count - 1 - i); k++) sum += line[i + k] * weights[k + radius];
                other[i] = sum / total;
            }
            line = other;
        }
        else
        {
            int size = (int)Math.Floor(sigma * 3 * Math.Sqrt(2 * Math.PI) / 4 + 0.5), half = size / 2;
            bool odd = size % 2 == 1;
            Average(line, other, size, half);
            Average(other, line, size, odd ? half : half - 1);
            Average(line, other, odd ? size : size + 1, half);
            line = other;
        }
        for (int i = 0; i < count; i++) data[start + i * step] = line[i];
    }

    /// Each point becomes the average of `size` points, `left` of them before it.
    static void Average(float[] from, float[] to, int size, int left)
    {
        double sum = 0;
        int count = from.Length;
        for (int i = 0; i < Math.Min(count, size - left); i++) sum += from[i];
        for (int i = 0; i < count; i++)
        {
            to[i] = (float)(sum / size);
            int next = i - left + size, gone = i - left;
            if (next < count) sum += from[next];
            if (gone >= 0) sum -= from[gone];
        }
    }

    double[] ColorMatrix(Node step)
    {
        var n = Numbers(Get(step, "values"));
        double v = n.Length > 0 ? n[0] : 1;
        switch (Get(step, "type") ?? "matrix")
        {
            case "matrix": return n.Length == 20 ? n : new double[] { 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0 };
            case "luminanceToAlpha": return new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2126, 0.7152, 0.0722, 0, 0 };
            case "saturate":
                return new[]
                {
                    0.213 + 0.787 * v, 0.715 - 0.715 * v, 0.072 - 0.072 * v, 0, 0, 0.213 - 0.213 * v, 0.715 + 0.285 * v, 0.072 - 0.072 * v, 0, 0,
                    0.213 - 0.213 * v, 0.715 - 0.715 * v, 0.072 + 0.928 * v, 0, 0, 0, 0, 0, 1, 0,
                };
            default: throw new NotSupportedException("feColorMatrix");
        }
    }

    static Layer Recolor(Layer source, double[] m)
    {
        var result = new Layer(source.Width, source.Height);
        var color = new double[5];
        color[4] = 1;
        for (int i = 0; i < source.Data.Length; i += 4)
        {
            color[3] = source.Data[i + 3];
            for (int c = 0; c < 3; c++) color[c] = color[3] == 0 ? 0 : source.Data[i + c] / color[3];
            double opacity = 0;
            for (int row = 3; row >= 0; row--)
            {
                double value = 0;
                for (int c = 0; c < 5; c++) value += m[row * 5 + c] * color[c];
                value = Math.Max(0, Math.Min(1, value));
                if (row == 3) opacity = value;
                result.Data[i + row] = (float)(row == 3 ? value : value * opacity);
            }
        }
        return result;
    }

    Layer Transfer(Layer source, Node step)
    {
        var m = new double[20];
        for (int c = 0; c < 4; c++)
        {
            string name = "feFunc" + "RGBA"[c];
            var function = step.Element.Elements().LastOrDefault(e => e.Name.LocalName == name);
            m[c * 6] = 1;
            if (function == null) continue;
            var node = Make(function, step);
            string type = Get(node, "type") ?? "identity";
            if (type == "identity") continue;
            if (type != "linear") throw new NotSupportedException(type);
            m[c * 6] = Number(Get(node, "slope") ?? "1");
            m[c * 5 + 4] = Number(Get(node, "intercept") ?? "0");
        }
        return Recolor(source, m);
    }
}
