// Reads an SVG into WPF's own shapes, which stay sharp at any size. The result has to look like it does in a
// browser. Anything it cannot draw that way (web pages inside, text on a curve) makes it give up, because a
// wrong picture is worse than a plain card.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

partial class Svg
{
    /// An element with its styles. What a <use> points to hangs below the <use> and takes its styles from there.
    class Node
    {
        public XElement Element;
        public Node Parent;
        public readonly Dictionary<string, string> Own = new Dictionary<string, string>();
        public string Kind { get { return Element.Name.LocalName; } }
    }

    class StyleRule { public string Selector; public int Weight; public Dictionary<string, string> Styles; }

    class Run { public Node Node; public string Text; public double X, Y, Dx, Dy; }

    static readonly HashSet<string> NotDrawn = new HashSet<string>
    {
        "defs", "style", "title", "desc", "metadata", "script", "symbol", "marker", "clipPath", "linearGradient", "radialGradient", "pattern",
        "filter", "mask", "animate", "animateTransform", "animateMotion", "set",
    };
    const string NumberPattern = @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?";

    readonly Dictionary<string, XElement> byId = new Dictionary<string, XElement>();
    readonly List<StyleRule> rules = new List<StyleRule>();
    Node root;
    Size view;
    double shown;
    /// How many pixels a unit takes, where the drawing is, when the picture is as large as it is ever shown.
    double pixels;
    /// The same at the size the file asks for.
    double screen;

    public static bool Is(string path) { return path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase); }

    /// The drawing, with its size as its bounds. Throws when there is something in it that cannot be drawn.
    /// `shown` is how many pixels long it will be at most; shadows and masks are made for that.
    public static DrawingImage Read(string path, double shown)
    {
        // Nothing outside the file is looked at.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = XmlReader.Create(file, settings))
        {
            var image = new DrawingImage(new Svg { shown = shown }.Draw(XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root));
            image.Freeze();
            return image;
        }
    }

    Drawing Draw(XElement svg)
    {
        foreach (var element in svg.DescendantsAndSelf())
        {
            var id = element.Attribute("id");
            if (id != null) byId[id.Value] = element;
            if (element.Name.LocalName == "style") ReadStyles(element.Value);
        }
        rules.Sort((a, b) => a.Weight - b.Weight);
        root = Make(svg, null);
        var box = ViewBox(root);
        double width = Size(root, "width", box.Width), height = Size(root, "height", box.Height);
        if (box.IsEmpty) box = new Rect(0, 0, width > 0 ? width : 300, height > 0 ? height : 150);
        // One side given: the other follows.
        if (width <= 0) width = height > 0 ? height * box.Width / box.Height : box.Width;
        if (height <= 0) height = width * box.Height / box.Width;
        view = box.Size;

        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            var frame = new Rect(0, 0, width, height);
            context.PushClip(new RectangleGeometry(frame));
            string ground = Regex.Match(Get(root, "background-color") ?? Get(root, "background") ?? "", @"^(?:#\w+|\w+(?:\([^)]*\))?)$").Value;
            context.DrawRectangle(ground == "" || ground == "none" ? Brushes.Transparent : new SolidColorBrush(ReadColor(root, ground)), null, frame);
            var fit = FitBox(box, frame, Get(root, "preserveAspectRatio") == "none");
            context.PushTransform(new MatrixTransform(fit));
            screen = Math.Sqrt(fit.M11 * fit.M22);
            pixels = shown / Math.Max(width, height) * screen;
            if (Real(root, "filter") != null || Real(root, "mask") != null || Real(root, "clip-path") != null) throw new NotSupportedException("root");
            foreach (var child in svg.Elements()) Draw(child, root, context);
        }
        return drawing;
    }

    double Size(Node node, string name, double whole)
    {
        string value = Get(node, name);
        return value == null || value.EndsWith("%") || value == "auto" ? 0 : Length(value, whole, 16);
    }

    static Matrix FitBox(Rect box, Rect frame, bool stretch)
    {
        double x = frame.Width / box.Width, y = frame.Height / box.Height;
        if (!stretch) x = y = Math.Min(x, y);
        return new Matrix(x, 0, 0, y, frame.X + (frame.Width - box.Width * x) / 2 - box.X * x, frame.Y + (frame.Height - box.Height * y) / 2 - box.Y * y);
    }

    Rect ViewBox(Node node)
    {
        var n = Numbers(Get(node, "viewBox"));
        return n.Length == 4 && n[2] > 0 && n[3] > 0 ? new Rect(n[0], n[1], n[2], n[3]) : Rect.Empty;
    }

    // --- styles

    Node Make(XElement element, Node parent)
    {
        var node = new Node { Element = element, Parent = parent };
        foreach (var attribute in element.Attributes()) node.Own[attribute.Name.LocalName] = attribute.Value;
        foreach (var rule in rules) if (Matches(rule.Selector, node)) Apply(rule.Styles, node.Own);
        string style;
        if (node.Own.TryGetValue("style", out style)) Apply(Styles(style), node.Own);
        return node;
    }

    static void Apply(Dictionary<string, string> styles, Dictionary<string, string> own) { foreach (var pair in styles) own[pair.Key] = pair.Value; }

    static Dictionary<string, string> Styles(string text)
    {
        var styles = new Dictionary<string, string>();
        foreach (var part in text.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon < 0) continue;
            string name = part.Substring(0, colon).Trim(), value = part.Substring(colon + 1).Replace("!important", "").Trim();
            var font = name == "font" ? Regex.Match(value, @"^(?:(italic|normal)\s+)?(?:(bold|normal|\d00)\s+)?([\d.]+[a-z%]+)(?:/\S+)?\s+(.+)$") : Match.Empty;
            if (!font.Success) { styles[name] = value; continue; }
            if (font.Groups[1].Success) styles["font-style"] = font.Groups[1].Value;
            if (font.Groups[2].Success) styles["font-weight"] = font.Groups[2].Value;
            styles["font-size"] = font.Groups[3].Value;
            styles["font-family"] = font.Groups[4].Value;
        }
        return styles;
    }

    void ReadStyles(string css)
    {
        css = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        // Animations, dark mode and the like: the drawing is shown as it is without them.
        css = Regex.Replace(css, @"@[\w-]+[^{;]*(?:;|\{(?:[^{}]*\{[^{}]*\})*[^{}]*\})", "");
        foreach (Match match in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
            foreach (var selector in match.Groups[1].Value.Split(',').Select(s => s.Trim()))
            {
                if (Regex.IsMatch(selector, @"[\[>+~]|:(?!root)")) continue; // States such as :hover, and what drawings hardly use.
                int weight = selector.Count(c => c == '#') * 10000 + selector.Count(c => c == '.' || c == ':') * 1000 + selector.Split(' ').Length;
                rules.Add(new StyleRule { Selector = selector, Weight = weight * 1000 + rules.Count, Styles = Styles(match.Groups[2].Value) });
            }
    }

    /// `.chart text`: the last part has to be this element, the others some of those around it.
    static bool Matches(string selector, Node node)
    {
        var parts = selector.Split(new[] { ' ', '\n', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !IsA(node, parts[parts.Length - 1])) return false;
        int left = parts.Length - 2;
        for (var around = node.Parent; around != null && left >= 0; around = around.Parent) if (IsA(around, parts[left])) left--;
        return left < 0;
    }

    static bool IsA(Node node, string part)
    {
        foreach (Match piece in Regex.Matches(part, @"[.#:]?[\w-]+|\*"))
        {
            string name = piece.Value.Substring(1), own;
            switch (piece.Value[0])
            {
                case '*': continue;
                case ':': if (node.Parent != null) return false; break;
                case '#': if (!node.Own.TryGetValue("id", out own) || own != name) return false; break;
                case '.': if (!node.Own.TryGetValue("class", out own) || !own.Split(' ', '\n').Contains(name)) return false; break;
                default: if (piece.Value != node.Kind) return false; break;
            }
        }
        return true;
    }

    string Get(Node node, string name)
    {
        string value;
        if (!node.Own.TryGetValue(name, out value) || value == "inherit") return null;
        if (value.Contains("var("))
            value = Regex.Replace(value, @"var\(\s*(--[\w-]+)\s*(?:,\s*((?:[^()]|\([^()]*\))*))?\)", m => Inherit(node, m.Groups[1].Value, m.Groups[2].Value));
        return value.Trim();
    }

    string Inherit(Node node, string name, string otherwise)
    {
        for (; node != null; node = node.Parent)
        {
            string value = Get(node, name);
            if (value != null) return value;
        }
        return otherwise;
    }

    // --- numbers

    static double Number(string text) { return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture); }

    static double[] Numbers(string text)
    {
        return text == null ? new double[0] : Regex.Matches(text, NumberPattern).Cast<Match>().Select(m => Number(m.Value)).ToArray();
    }

    static double Length(string text, double whole, double em)
    {
        var match = Regex.Match(text.Trim(), "^(" + NumberPattern + ")(px|%|em|rem|pt|mm|cm|in)?$");
        if (!match.Success) throw new NotSupportedException(text);
        double value = Number(match.Groups[1].Value);
        switch (match.Groups[2].Value)
        {
            case "%": return value / 100 * whole;
            case "em": return value * em;
            case "rem": return value * 16;
            case "pt": return value * 96 / 72;
            case "in": return value * 96;
            case "cm": return value * 96 / 2.54;
            case "mm": return value * 96 / 25.4;
            default: return value;
        }
    }

    double Length(Node node, string name, double whole, double otherwise)
    {
        string value = Get(node, name);
        return string.IsNullOrEmpty(value) || value == "auto" ? otherwise : Length(value, whole, FontSize(node));
    }

    double FontSize(Node node)
    {
        if (node == null) return 16;
        string own = Get(node, "font-size");
        double around = FontSize(node.Parent);
        return own == null ? around : Length(own, around, around);
    }

    static Matrix ReadTransform(string text)
    {
        var all = Matrix.Identity;
        foreach (Match match in Regex.Matches(text ?? "", @"(\w+)\s*\(([^)]*)\)"))
        {
            var n = Numbers(match.Groups[2].Value);
            var one = Matrix.Identity;
            switch (match.Groups[1].Value)
            {
                case "translate": one.Translate(n[0], n.Length > 1 ? n[1] : 0); break;
                case "translateX": one.Translate(n[0], 0); break;
                case "translateY": one.Translate(0, n[0]); break;
                case "scale": one.Scale(n[0], n.Length > 1 ? n[1] : n[0]); break;
                case "rotate": one.RotateAt(n[0], n.Length > 2 ? n[1] : 0, n.Length > 2 ? n[2] : 0); break;
                case "matrix": one = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]); break;
                case "skewX": one.Skew(n[0], 0); break;
                case "skewY": one.Skew(0, n[0]); break;
                default: throw new NotSupportedException(match.Value);
            }
            all.Prepend(one);
        }
        return all;
    }

    XElement Linked(string link)
    {
        var match = Regex.Match(link ?? "", @"#([^)'""\s]+)");
        XElement element;
        if (!match.Success || !byId.TryGetValue(match.Groups[1].Value, out element)) throw new NotSupportedException(link);
        return element;
    }

    // --- drawing

    void Draw(XElement element, Node parent, DrawingContext context)
    {
        var node = Make(element, parent);
        bool foreign = element.Name.NamespaceName != "" && element.Name.NamespaceName != root.Element.Name.NamespaceName;
        if (foreign || NotDrawn.Contains(node.Kind) || Get(node, "display") == "none" || Inherit(node, "visibility", "") == "hidden") return;
        if ((Get(node, "mix-blend-mode") ?? "normal") != "normal") throw new NotSupportedException("mix-blend-mode");
        double outerPixels = pixels, outerScreen = screen;
        int pushed = 0;
        var transform = ReadTransform(Get(node, "transform"));
        if (!transform.IsIdentity)
        {
            string origin = Get(node, "transform-origin");
            if (origin != null && Numbers(origin).Any(n => n != 0)) throw new NotSupportedException("transform-origin");
            context.PushTransform(new MatrixTransform(transform));
            pushed++;
            Grow(transform);
        }
        double opacity = Length(node, "opacity", 1, 1);
        if (opacity < 1) { context.PushOpacity(opacity); pushed++; }
        string clip = Real(node, "clip-path"), mask = Real(node, "mask"), filter = Real(node, "filter");
        if (clip == null && mask == null && filter == null) DrawContent(node, context);
        else
        {
            var graphic = new DrawingGroup();
            using (var inside = graphic.Open()) DrawContent(node, inside);
            var box = BoxOf(graphic);
            if (clip != null) { context.PushClip(Clip(clip, box)); pushed++; }
            if (mask != null) { context.PushOpacityMask(Mask(mask, box)); pushed++; }
            if (filter != null) DrawFiltered(filter, graphic, box, context);
            else context.DrawDrawing(graphic);
        }
        for (; pushed > 0; pushed--) context.Pop();
        pixels = outerPixels;
        screen = outerScreen;
    }

    void Grow(Matrix by)
    {
        double scale = Math.Sqrt(Math.Abs(by.Determinant));
        pixels *= scale;
        screen *= scale;
    }

    /// The link of an effect, or null.
    string Real(Node node, string name)
    {
        string value = Get(node, name);
        return string.IsNullOrEmpty(value) || value == "none" ? null : value;
    }

    void DrawContent(Node node, DrawingContext context)
    {
        var element = node.Element;
        bool pushed = false;
        Action<Matrix> push = matrix => { context.PushTransform(new MatrixTransform(matrix)); pushed = true; Grow(matrix); };
        switch (node.Kind)
        {
            case "g": case "a": case "switch":
                foreach (var child in element.Elements()) Draw(child, node, context);
                break;
            case "svg":
                push(FitBox(InnerBox(node), Frame(node), false));
                foreach (var child in element.Elements()) Draw(child, node, context);
                break;
            case "use":
                var target = Linked(Get(node, "href"));
                var frame = Frame(node);
                if (target.Name.LocalName == "symbol")
                {
                    var symbol = Make(target, node);
                    var box = ViewBox(symbol);
                    push(box.IsEmpty ? new Matrix(1, 0, 0, 1, frame.X, frame.Y) : FitBox(box, frame, false));
                    foreach (var child in target.Elements()) Draw(child, symbol, context);
                }
                else
                {
                    push(new Matrix(1, 0, 0, 1, frame.X, frame.Y));
                    Draw(target, node, context);
                }
                break;
            case "text": DrawText(node, context); break;
            case "image": context.DrawImage(Embedded(Get(node, "href")), Frame(node)); break;
            default:
                var shape = Shape(node);
                if (shape == null) break;
                Paint(node, shape, context);
                if (node.Kind == "line" || node.Kind == "path" || node.Kind == "polyline") DrawMarkers(node, shape, context);
                break;
        }
        if (pushed) context.Pop();
    }

    Rect Frame(Node node)
    {
        double width = Length(node, "width", view.Width, view.Width), height = Length(node, "height", view.Height, view.Height);
        return new Rect(Length(node, "x", view.Width, 0), Length(node, "y", view.Height, 0), Math.Max(0, width), Math.Max(0, height));
    }

    Rect InnerBox(Node node)
    {
        var box = ViewBox(node);
        return box.IsEmpty ? new Rect(Frame(node).Size) : box;
    }

    Geometry Shape(Node node)
    {
        double w = view.Width, h = view.Height;
        switch (node.Kind)
        {
            case "rect":
                var frame = new Rect(Length(node, "x", w, 0), Length(node, "y", h, 0), Math.Max(0, Length(node, "width", w, 0)), Math.Max(0, Length(node, "height", h, 0)));
                double rx = Length(node, "rx", frame.Width, -1), ry = Length(node, "ry", frame.Height, -1);
                if (rx < 0) rx = Math.Max(0, ry);
                if (ry < 0) ry = rx;
                return frame.Width == 0 || frame.Height == 0 ? null : new RectangleGeometry(frame, Math.Min(rx, frame.Width / 2), Math.Min(ry, frame.Height / 2));
            case "circle": case "ellipse":
                double r = Length(node, "r", Math.Sqrt((w * w + h * h) / 2), 0);
                bool circle = node.Kind == "circle";
                return new EllipseGeometry(new Point(Length(node, "cx", w, 0), Length(node, "cy", h, 0)), circle ? r : Length(node, "rx", w, 0), circle ? r : Length(node, "ry", h, 0));
            case "line":
                return new LineGeometry(new Point(Length(node, "x1", w, 0), Length(node, "y1", h, 0)), new Point(Length(node, "x2", w, 0), Length(node, "y2", h, 0)));
            case "polyline": case "polygon":
                var n = Numbers(Get(node, "points"));
                var points = Enumerable.Range(0, n.Length / 2).Select(i => new Point(n[i * 2], n[i * 2 + 1])).ToList();
                if (points.Count < 2) return null;
                var figure = new PathFigure(points[0], new[] { new PolyLineSegment(points.Skip(1), true) }, node.Kind == "polygon");
                return new PathGeometry(new[] { figure }) { FillRule = Rule(node) };
            case "path":
                string data = Get(node, "d");
                return string.IsNullOrEmpty(data) || data == "none" ? null : Geometry.Parse((Rule(node) == FillRule.Nonzero ? "F1 " : "F0 ") + data);
            default: throw new NotSupportedException(node.Kind);
        }
    }

    FillRule Rule(Node node) { return Inherit(node, "fill-rule", Inherit(node, "clip-rule", "")) == "evenodd" ? FillRule.EvenOdd : FillRule.Nonzero; }

    Geometry Clip(string link, Rect box)
    {
        var clip = Make(Linked(link), root);
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        var transform = ReadTransform(Get(clip, "transform"));
        if (Get(clip, "clipPathUnits") == "objectBoundingBox" && !box.IsEmpty) transform.Append(new Matrix(box.Width, 0, 0, box.Height, box.X, box.Y));
        group.Transform = new MatrixTransform(transform);
        foreach (var child in clip.Element.Elements())
        {
            var node = Make(child, clip);
            var shape = Shape(node);
            if (shape == null) continue;
            if (Real(node, "clip-path") != null) throw new NotSupportedException("clip-path");
            shape = shape.Clone();
            shape.Transform = new MatrixTransform(ReadTransform(Get(node, "transform")));
            group.Children.Add(shape);
        }
        return group;
    }

    void Paint(Node node, Geometry shape, DrawingContext context)
    {
        Brush fill = node.Kind == "line" ? null : ReadBrush(node, "fill", "black", shape.Bounds);
        var pen = ReadPen(node, shape.Bounds);
        bool strokeFirst = Inherit(node, "paint-order", "").StartsWith("stroke");
        if (strokeFirst) context.DrawGeometry(null, pen, shape);
        context.DrawGeometry(fill, strokeFirst ? null : pen, shape);
    }

    Pen ReadPen(Node node, Rect box)
    {
        var brush = ReadBrush(node, "stroke", "none", box);
        double width = Length(Inherit(node, "stroke-width", "1"), view.Width, FontSize(node));
        if (brush == null || width <= 0) return null;
        if (Get(node, "vector-effect") == "non-scaling-stroke") width /= screen;
        string cap = Inherit(node, "stroke-linecap", ""), join = Inherit(node, "stroke-linejoin", ""), dashes = Inherit(node, "stroke-dasharray", "none");
        var ends = cap == "round" ? PenLineCap.Round : cap == "square" ? PenLineCap.Square : PenLineCap.Flat;
        var pen = new Pen(brush, width)
        {
            StartLineCap = ends, EndLineCap = ends, DashCap = ends, MiterLimit = Math.Max(1, Number(Inherit(node, "stroke-miterlimit", "4"))),
            LineJoin = join == "round" ? PenLineJoin.Round : join == "bevel" ? PenLineJoin.Bevel : PenLineJoin.Miter,
        };
        var pattern = Numbers(dashes);
        if (pattern.Sum() > 0) pen.DashStyle = new DashStyle(pattern.Select(d => d / width), Length(Inherit(node, "stroke-dashoffset", "0"), view.Width, 16) / width);
        return pen;
    }

    /// `box` is the shape's own: gradients are mostly given in fractions of it.
    Brush ReadBrush(Node node, string name, string otherwise, Rect box)
    {
        string value = Inherit(node, name, otherwise);
        double opacity = Length(Inherit(node, name + "-opacity", "1"), 1, 1);
        if (value == "none") return null;
        if (value.StartsWith("url("))
        {
            var source = Linked(value);
            var server = source.Name.LocalName == "pattern" ? Pattern(source, box) : Gradient(source, box);
            if (server != null) server.Opacity = opacity;
            return server;
        }
        var color = ReadColor(node, value);
        return color.A == 0 ? null : new SolidColorBrush(color) { Opacity = opacity };
    }

    Color ReadColor(Node node, string value)
    {
        if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) value = Inherit(node, "color", "black");
        if (value == "transparent") return Colors.Transparent;
        // CSS writes the opacity last, WPF first.
        if (value[0] == '#' && value.Length == 5) value = "#" + value[4] + value.Substring(1, 3);
        if (value[0] == '#' && value.Length == 9) value = "#" + value.Substring(7) + value.Substring(1, 6);
        var function = Regex.Match(value, @"^(rgb|hsl)a?\(([^)]*)\)$");
        if (!function.Success) return (Color)ColorConverter.ConvertFromString(value);
        var parts = Regex.Matches(function.Groups[2].Value, NumberPattern + "%?").Cast<Match>().Select(m => m.Value).ToArray();
        Func<int, double, double> part = (i, whole) => Length(parts[i], whole, 1);
        double alpha = parts.Length > 3 ? part(3, 1) : 1;
        if (function.Groups[1].Value == "rgb") return Color.FromArgb(Scaler.Clamp((float)(alpha * 255 + 0.5)), Scaler.Clamp((float)part(0, 255)), Scaler.Clamp((float)part(1, 255)), Scaler.Clamp((float)part(2, 255)));
        double hue = (part(0, 360) % 360 + 360) % 360 / 30, saturation = part(1, 1), light = part(2, 1), reach = saturation * Math.Min(light, 1 - light);
        Func<int, byte> channel = n =>
        {
            double k = (n + hue) % 12;
            return Scaler.Clamp((float)((light - reach * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))) * 255 + 0.5));
        };
        return Color.FromArgb(Scaler.Clamp((float)(alpha * 255 + 0.5)), channel(0), channel(8), channel(4));
    }

    Brush Gradient(XElement element, Rect box)
    {
        // A gradient can take what it does not say itself from another one.
        var chain = new List<Node>();
        for (var next = element; next != null && chain.Count < 9;)
        {
            chain.Add(Make(next, root));
            string link = Get(chain.Last(), "href");
            next = link == null ? null : Linked(link);
        }
        Func<string, string, string> get = (name, otherwise) => chain.Select(n => Get(n, name)).FirstOrDefault(v => v != null) ?? otherwise;
        bool absolute = get("gradientUnits", "") == "userSpaceOnUse";
        if (!absolute && (box.IsEmpty || box.Width == 0 || box.Height == 0)) return null;
        Func<string, string, double, double> place = (name, otherwise, whole) => Length(get(name, otherwise), absolute ? whole : 1, 16);
        GradientBrush brush;
        if (element.Name.LocalName == "radialGradient")
        {
            string cx = get("cx", "50%"), cy = get("cy", "50%");
            double r = place("r", "50%", view.Width);
            brush = new RadialGradientBrush
            {
                Center = new Point(place("cx", cx, view.Width), place("cy", cy, view.Height)), RadiusX = r, RadiusY = r,
                GradientOrigin = new Point(place("fx", cx, view.Width), place("fy", cy, view.Height)),
            };
        }
        else
        {
            brush = new LinearGradientBrush
            {
                StartPoint = new Point(place("x1", "0", view.Width), place("y1", "0", view.Height)),
                EndPoint = new Point(place("x2", "100%", view.Width), place("y2", "0", view.Height)),
            };
        }
        brush.MappingMode = BrushMappingMode.Absolute;
        var transform = ReadTransform(get("gradientTransform", ""));
        if (!absolute) transform.Append(new Matrix(box.Width, 0, 0, box.Height, box.X, box.Y));
        brush.Transform = new MatrixTransform(transform);
        string spread = get("spreadMethod", "");
        brush.SpreadMethod = spread == "reflect" ? GradientSpreadMethod.Reflect : spread == "repeat" ? GradientSpreadMethod.Repeat : GradientSpreadMethod.Pad;
        var owner = chain.FirstOrDefault(n => n.Element.Elements().Any(e => e.Name.LocalName == "stop"));
        if (owner == null) return null;
        foreach (var stop in owner.Element.Elements().Where(e => e.Name.LocalName == "stop").Select(e => Make(e, owner)))
        {
            var color = ReadColor(stop, Get(stop, "stop-color") ?? "black");
            color.A = Scaler.Clamp((float)(color.A * Length(stop, "stop-opacity", 1, 1) + 0.5));
            brush.GradientStops.Add(new GradientStop(color, Length(stop, "offset", 1, 0)));
        }
        return brush;
    }

    Brush Pattern(XElement element, Rect box)
    {
        var pattern = Make(element, root);
        if (Real(pattern, "href") != null) throw new NotSupportedException("pattern href");
        var place = AreaOf(pattern, "patternUnits", box, "0", "0");
        if (place.IsEmpty || place.Width == 0 || place.Height == 0) return null;
        var tile = new Rect(place.Size);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.PushClip(new RectangleGeometry(tile));
            var inner = ViewBox(pattern);
            if (!inner.IsEmpty) context.PushTransform(new MatrixTransform(FitBox(inner, tile, false)));
            else if (Get(pattern, "patternContentUnits") == "objectBoundingBox") context.PushTransform(new ScaleTransform(box.Width, box.Height));
            foreach (var child in element.Elements()) Draw(child, pattern, context);
        }
        return new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, Viewport = place, ViewportUnits = BrushMappingMode.Absolute, Viewbox = tile, ViewboxUnits = BrushMappingMode.Absolute,
            Transform = new MatrixTransform(ReadTransform(Get(pattern, "patternTransform"))),
        };
    }

    /// Arrow heads.
    void DrawMarkers(Node node, Geometry shape, DrawingContext context)
    {
        foreach (var end in new[] { "marker-start", "marker-end" })
        {
            string link = Inherit(node, end, "none");
            if (link == "none") continue;
            var marker = Make(Linked(link), root);
            Point at, direction;
            PathGeometry.CreateFromGeometry(shape).GetPointAtFractionLength(end == "marker-start" ? 0 : 1, out at, out direction);
            double angle = Math.Atan2(direction.Y, direction.X) * 180 / Math.PI;
            string turn = Get(marker, "orient") ?? "0";
            if (turn == "auto-start-reverse") angle += end == "marker-start" ? 180 : 0;
            else if (turn != "auto") angle = Numbers(turn).FirstOrDefault();
            double width = Length(marker, "markerWidth", 1, 3), height = Length(marker, "markerHeight", 1, 3);
            double unit = Get(marker, "markerUnits") == "userSpaceOnUse" ? 1 : Length(Inherit(node, "stroke-width", "1"), view.Width, 16);
            var box = ViewBox(marker);
            double scale = (box.IsEmpty ? 1 : Math.Min(width / box.Width, height / box.Height)) * unit;
            var place = Matrix.Identity;
            place.Translate(-Length(marker, "refX", 1, 0), -Length(marker, "refY", 1, 0));
            place.Scale(scale, scale);
            place.Rotate(angle);
            place.Translate(at.X, at.Y);
            context.PushTransform(new MatrixTransform(place));
            foreach (var child in marker.Element.Elements()) Draw(child, marker, context);
            context.Pop();
        }
    }

    static BitmapSource Embedded(string link)
    {
        var data = Regex.Match(link ?? "", @"^data:image/(?:png|jpe?g|gif|webp|bmp);base64,", RegexOptions.IgnoreCase);
        if (!data.Success) throw new NotSupportedException("image");
        return BitmapFrame.Create(new MemoryStream(Convert.FromBase64String(link.Substring(data.Length))), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
    }

    // --- text

    void DrawText(Node text, DrawingContext context)
    {
        var runs = new List<Run>();
        Collect(text, runs);
        double x = 0, y = 0;
        for (int first = 0, next; first < runs.Count; first = next)
        {
            // What lies between two given positions is centered or right-aligned as one piece.
            for (next = first + 1; next < runs.Count && double.IsNaN(runs[next].X); next++) { }
            var piece = runs.GetRange(first, next - first);
            if (!double.IsNaN(piece[0].X)) x = piece[0].X;
            double width = piece.Sum(run => run.Dx + Letters(run).Sum(l => l.Item2));
            string anchor = Inherit(piece[0].Node, "text-anchor", "start");
            x -= anchor == "middle" ? width / 2 : anchor == "end" ? width : 0;
            foreach (var run in piece)
            {
                if (!double.IsNaN(run.Y)) y = run.Y;
                x += run.Dx;
                y += run.Dy;
                foreach (var letters in Letters(run))
                {
                    DrawLetters(run.Node, letters.Item1, new Point(x, y), context);
                    x += letters.Item2;
                }
            }
        }
    }

    void Collect(Node node, List<Run> runs)
    {
        Func<string, double, double, double> place = (name, whole, otherwise) =>
        {
            string value = Get(node, name);
            if (string.IsNullOrEmpty(value)) return otherwise;
            // One place for each letter, as programs that convert PDFs write it.
            if (Regex.IsMatch(value.Trim(), @"[\s,]")) throw new NotSupportedException(name);
            return Length(value, whole, FontSize(node));
        };
        bool top = node.Kind == "text";
        if (Get(node, "rotate") != null || Get(node, "writing-mode") != null) throw new NotSupportedException("rotate");
        runs.Add(new Run
        {
            Node = node, Text = "", X = place("x", view.Width, top ? 0 : double.NaN), Y = place("y", view.Height, top ? 0 : double.NaN),
            Dx = place("dx", view.Width, 0), Dy = place("dy", view.Height, 0),
        });
        foreach (var child in node.Element.Nodes())
        {
            var text = child as XText;
            var element = child as XElement;
            if (text != null)
            {
                string value = Regex.Replace(text.Value, @"\s+", " ");
                var before = runs.LastOrDefault(run => run.Text != "");
                if (before == null || before.Text.EndsWith(" ")) value = value.TrimStart();
                if (Inherit(node, "text-transform", "") == "uppercase") value = value.ToUpperInvariant();
                runs.Add(new Run { Node = node, Text = value, X = double.NaN, Y = double.NaN });
            }
            else if (element != null && (element.Name.LocalName == "tspan" || element.Name.LocalName == "a")) Collect(Make(element, node), runs);
            else if (element != null && !NotDrawn.Contains(element.Name.LocalName)) throw new NotSupportedException(element.Name.LocalName);
        }
        if (top && runs.Any(run => run.Text != "")) runs.Last(run => run.Text != "").Text = runs.Last(run => run.Text != "").Text.TrimEnd();
    }

    /// The run as it is drawn, with its width; letter by letter when they are spaced out.
    IEnumerable<Tuple<FormattedText, double>> Letters(Run run)
    {
        if (run.Text == "") yield break;
        double end = 0;
        string value = Inherit(run.Node, "letter-spacing", "normal");
        double space = value == "normal" ? 0 : Length(value, 1, FontSize(run.Node));
        string length = Get(run.Node, "textLength");
        if (length != null)
        {
            if (Get(run.Node, "lengthAdjust") == "spacingAndGlyphs" || run.Text.Length < 2) throw new NotSupportedException("textLength");
            double more = (Length(length, view.Width, 16) - Format(run.Node, run.Text).WidthIncludingTrailingWhitespace - space * run.Text.Length) / (run.Text.Length - 1);
            space += more;
            end = -more; // It goes between the letters, not behind the last one.
        }
        if (space == 0)
        {
            var whole = Format(run.Node, run.Text);
            yield return Tuple.Create(whole, whole.WidthIncludingTrailingWhitespace);
            yield break;
        }
        // Measured from the start each time: pairs such as "To" stand closer together than the letters alone.
        double before = 0;
        for (int i = 0; i < run.Text.Length; i++)
        {
            double width = Format(run.Node, run.Text.Substring(0, i + 1)).WidthIncludingTrailingWhitespace;
            yield return Tuple.Create(Format(run.Node, run.Text[i].ToString()), width - before + space + (i == run.Text.Length - 1 ? end : 0));
            before = width;
        }
    }

    Typeface Face(Node node)
    {
        // Names that stand for whatever the system uses.
        string family = Inherit(node, "font-family", "Times New Roman").Replace("'", "").Replace("\"", "");
        family = Regex.Replace(family, @"(?<![\w-])(?:ui-)?monospace\b", "Consolas");
        family = Regex.Replace(family, @"(?<![\w-])(?:system-ui|-apple-system|ui-sans-serif|BlinkMacSystemFont)\b", "Segoe UI");
        family = Regex.Replace(Regex.Replace(family, @"(?<![\w-])sans-serif\b", "Arial"), @"(?<![\w-])serif\b", "Times New Roman");
        string weight = Inherit(node, "font-weight", "400"), style = Inherit(node, "font-style", "normal");
        int number;
        if (!int.TryParse(weight, out number)) number = weight.StartsWith("bold") ? 700 : 400;
        return new Typeface(new FontFamily(family), style == "normal" ? FontStyles.Normal : FontStyles.Italic, FontWeight.FromOpenTypeWeight(Math.Max(1, Math.Min(999, number))), FontStretches.Normal);
    }

    FormattedText Format(Node node, string text)
    {
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(node), Math.Max(0.01, FontSize(node)), Brushes.Black, 1);
    }

    /// How far below the given point the letters' own line lies, by the measures of the font.
    double BaselineShift(Node node)
    {
        string name = Inherit(node, "dominant-baseline", Inherit(node, "alignment-baseline", "auto"));
        if (name == "auto" || name == "alphabetic" || name == "baseline") return 0;
        GlyphTypeface font;
        if (!Face(node).TryGetGlyphTypeface(out font)) throw new NotSupportedException("font");
        double above = font.Baseline, below = font.Height - font.Baseline;
        switch (name)
        {
            case "middle": return FontSize(node) * font.XHeight / 2;
            case "central": return FontSize(node) * (above - below) / 2;
            case "hanging": return FontSize(node) * above * 0.8;
            case "text-before-edge": case "text-top": return FontSize(node) * above;
            case "text-after-edge": case "ideographic": case "text-bottom": return -FontSize(node) * below;
            default: throw new NotSupportedException(name);
        }
    }

    void DrawLetters(Node node, FormattedText text, Point at, DrawingContext context)
    {
        var corner = new Point(at.X, at.Y + BaselineShift(node) - text.Baseline);
        // Letters painted with a gradient, or outlined, are drawn as shapes.
        bool plain = !Inherit(node, "fill", "").StartsWith("url(") && ReadPen(node, new Rect(0, 0, 1, 1)) == null;
        var fill = plain ? ReadBrush(node, "fill", "black", Rect.Empty) : null;
        if (plain && fill == null) return;
        if (plain)
        {
            text.SetForegroundBrush(fill);
            context.DrawText(text, corner);
        }
        else Paint(node, text.BuildGeometry(corner), context);
    }
}
