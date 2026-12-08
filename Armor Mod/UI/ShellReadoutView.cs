using System;
using System.Globalization;
using System.Xml.Linq;
using Assets.Scripts.Craft.Parts;
using Jundroo.Juicy.Widgets;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ArmorFragments.UI
{
    // The Shell panel's performance rows: a graph of the plate beaten against range (square, 30 and 60 degrees, with the shell's speed
    // faint behind them and the target plate as a dashed line), then the target plate's settings, then a table of what happens to the
    // shell at the target plate at five ranges and five angles. Hovering the graph reads out its values at that range; hovering a cell
    // gives its breakdown under the table. The numbers come from ShellReadout and are worked out again once the shell's settings have
    // stopped changing for a moment.
    internal sealed class ShellReadoutView : MonoBehaviour
    {
        private const float LegendHeight = 18f, AxisHeight = 16f, PlotHeight = 150f;
        private const float PlotLeft = 36f, PlotRight = 44f;
        private const float HeaderRow = 18f, CellRow = 32f, DetailsHeight = 80f, Gap = 6f;
        private const float RowLabelShare = 0.15f;
        private const float Settle = 0.2f;

        private static readonly Color32 Background = new Color32(0, 0, 0, 70);
        private static readonly Color32 Grid = new Color32(255, 255, 255, 28);
        private static readonly Color32[] AngleColors =
        {
            new Color32(235, 235, 235, 255),   // 0 deg: white
            new Color32(240, 170, 60, 255),    // 30 deg: amber
            new Color32(90, 160, 240, 255),    // 60 deg: blue
        };
        private static readonly Color32 SpeedColor = new Color32(160, 160, 160, 110);
        private static readonly Color32 TargetColor = new Color32(230, 80, 80, 220);

        private static readonly Color ThroughCell = new Color(0.16f, 0.42f, 0.22f, 0.85f);
        private static readonly Color StoppedCell = new Color(0.48f, 0.16f, 0.16f, 0.85f);
        private static readonly Color RicochetCell = new Color(0.18f, 0.30f, 0.52f, 0.85f);
        private static readonly Color GlanceCell = new Color(0.30f, 0.24f, 0.50f, 0.85f);
        private static readonly Color BurstCell = new Color(0.30f, 0.30f, 0.30f, 0.85f);
        private static readonly Color ShatterTint = new Color(0.85f, 0.45f, 0.10f, 1f);

        private const string Hint = "Hover a cell for its breakdown. Green: through (share of energy kept), red: stopped, blue: ricochet, " +
                                    "purple: glances off (stopped on the slope, skids away), grey: bursts on the face; orange: a real chance it shatters.";

        private PartScript cannonPart;
        private Func<string> signature;
        private string lastSignature;
        private float computeAt = -1f;
        private ShellReadout.Result result;

        private TMP_Text font;
        private RectTransform plot;
        private RawImage plotImage;
        private Texture2D texture;
        private Vector2 drawnSize;
        private float yMax = 100f, vMax = 1000f;
        private TMP_Text legend, yTop, yMid, vTop, vMid;
        private TMP_Text[] xLabels;
        private RectTransform crosshair;

        private RectTransform table;
        private Image[,] cellBackgrounds;
        private TMP_Text[,] cellTexts;
        private TMP_Text details;
        private int hoveredRow = -1, hoveredColumn = -1;

        // Adds the performance rows to 'builder', under a header of their own (folded away with it).
        public static void Build(PanelBuilder builder, PartScript cannonPart, Func<string> signature)
        {
            TMP_Text font = builder.Parent.GetComponentInChildren<TMP_Text>(true);
            if (font == null) return;

            builder.Header("Performance");
            RectTransform graphBox = Box(builder.Parent, LegendHeight + PlotHeight + AxisHeight);

            builder.TextInput("Target plate (mm)", "The plate the table below shoots at (and the dashed line on the graph). Kept for this session.",
                ShellReadout.TargetMm.ToString("F0", CultureInfo.InvariantCulture), 5, text =>
                {
                    float mm;
                    if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out mm) && mm > 0f && mm < 5000f)
                    {
                        ShellReadout.TargetMm = mm;
                        ShellReadout.TargetVersion++;
                    }
                }, "100");
            builder.Toggle("Target face-hardened", "Off: rolled armor of the reference hardness. On: a face-hardened plate (harder face: more ricochets and shatter).",
                ShellReadout.TargetFaceHardened, on =>
                {
                    ShellReadout.TargetFaceHardened = on;
                    ShellReadout.TargetVersion++;
                });

            RectTransform tableBox = Box(builder.Parent, HeaderRow + ShellReadout.TableRanges.Length * CellRow + Gap + DetailsHeight);

            ShellReadoutView view = graphBox.gameObject.AddComponent<ShellReadoutView>();
            view.cannonPart = cannonPart;
            view.signature = signature;
            view.font = font;
            view.MakeGraph(graphBox);
            view.MakeTable(tableBox);
            view.Recompute();
        }

        // A row of the panel 'height' tall that the mod draws in.
        private static RectTransform Box(Widget parent, float height)
        {
            Widget row = parent.Context.CreateWidget(new XElement("VerticalLayout", new XAttribute("class", "vertical-layout")),
                                                     parent, parent.Stylesheet);
            LayoutElement rowSize = row.gameObject.GetComponent<LayoutElement>() ?? row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = height;

            GameObject box = new GameObject("ArmorFragments performance", typeof(RectTransform));
            box.transform.SetParent(row.transform, false);
            LayoutElement size = box.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = height;
            size.flexibleWidth = 1f;
            RectTransform rect = (RectTransform)box.transform;
            rect.sizeDelta = new Vector2(rect.sizeDelta.x, height);
            RedrawWhenShown.On(row);
            return rect;
        }

        // ---- Building ----

        private void MakeGraph(RectTransform box)
        {
            legend = Label(box, "legend", 11f, TextAlignmentOptions.Left);
            Place(legend.rectTransform, 0f, 1f, 1f, 1f, PlotLeft, -LegendHeight, -2f, 0f);

            plot = Rect(box, "plot");
            Place(plot, 0f, 0f, 1f, 1f, PlotLeft, AxisHeight, -PlotRight, -LegendHeight);
            plotImage = plot.gameObject.AddComponent<RawImage>();
            plotImage.raycastTarget = false;

            yTop = Label(box, "y top", 10f, TextAlignmentOptions.TopRight);
            Place(yTop.rectTransform, 0f, 1f, 0f, 1f, 0f, -LegendHeight - 14f, PlotLeft - 3f, -LegendHeight);
            yMid = Label(box, "y mid", 10f, TextAlignmentOptions.Right);
            vTop = Label(box, "v top", 10f, TextAlignmentOptions.TopLeft);
            Place(vTop.rectTransform, 1f, 1f, 1f, 1f, -PlotRight + 3f, -LegendHeight - 14f, 0f, -LegendHeight);
            vMid = Label(box, "v mid", 10f, TextAlignmentOptions.Left);
            float midY = AxisHeight + PlotHeight * 0.5f;
            Place(yMid.rectTransform, 0f, 0f, 0f, 0f, 0f, midY - 7f, PlotLeft - 3f, midY + 7f);
            Place(vMid.rectTransform, 1f, 0f, 1f, 0f, -PlotRight + 3f, midY - 7f, 0f, midY + 7f);
            yTop.color = yMid.color = font.color;
            vTop.color = vMid.color = SpeedColor;

            int ticks = Mathf.RoundToInt(ShellReadout.GraphRange / 1000f) + 1;
            xLabels = new TMP_Text[ticks];
            for (int i = 0; i < ticks; i++)
            {
                float x = i / (float)(ticks - 1);
                xLabels[i] = Label(plot, "x " + i, 10f, i == 0 ? TextAlignmentOptions.TopLeft : i == ticks - 1 ? TextAlignmentOptions.TopRight : TextAlignmentOptions.Top);
                Place(xLabels[i].rectTransform, x, 0f, x, 0f, i == 0 ? 0f : i == ticks - 1 ? -60f : -30f, -AxisHeight, i == 0 ? 60f : i == ticks - 1 ? 0f : 30f, 0f);
                xLabels[i].text = i == 0 ? "0 m" : i + " km";
            }

            crosshair = Rect(plot, "crosshair");
            Image line = crosshair.gameObject.AddComponent<Image>();
            line.color = new Color(1f, 1f, 1f, 0.5f);
            line.raycastTarget = false;
            Place(crosshair, 0f, 0f, 0f, 1f, 0f, 0f, 1f, 0f);
            crosshair.gameObject.SetActive(false);
        }

        private void MakeTable(RectTransform box)
        {
            table = box;
            int rows = ShellReadout.TableRanges.Length, columns = ShellReadout.TableAngles.Length;
            cellBackgrounds = new Image[rows, columns];
            cellTexts = new TMP_Text[rows, columns];

            for (int c = 0; c < columns; c++)
            {
                TMP_Text head = Label(box, "angle " + c, 11f, TextAlignmentOptions.Center);
                ColumnPlace(head.rectTransform, c, 0f, HeaderRow);
                head.text = ShellReadout.TableAngles[c].ToString("F0", CultureInfo.InvariantCulture) + "°";
            }
            for (int r = 0; r < rows; r++)
            {
                float top = HeaderRow + r * CellRow;
                TMP_Text side = Label(box, "range " + r, 11f, TextAlignmentOptions.Left);
                Place(side.rectTransform, 0f, 1f, RowLabelShare, 1f, 2f, -top - CellRow, 0f, -top);
                float range = ShellReadout.TableRanges[r];
                side.text = range <= 0f ? "Muzzle" : range.ToString("F0", CultureInfo.InvariantCulture) + " m";

                for (int c = 0; c < columns; c++)
                {
                    RectTransform cell = Rect(box, "cell " + r + " " + c);
                    ColumnPlace(cell, c, top, CellRow);
                    Image background = cell.gameObject.AddComponent<Image>();
                    background.raycastTarget = false;
                    background.color = BurstCell;
                    cellBackgrounds[r, c] = background;
                    TMP_Text text = Label(cell, "text", 11f, TextAlignmentOptions.Center);
                    Place(text.rectTransform, 0f, 0f, 1f, 1f, 1f, 1f, -1f, -1f);
                    text.color = Color.white;
                    cellTexts[r, c] = text;
                }
            }

            details = Label(box, "details", 11f, TextAlignmentOptions.TopLeft);
            float detailsTop = HeaderRow + rows * CellRow + Gap;
            Place(details.rectTransform, 0f, 1f, 1f, 1f, 2f, -detailsTop - DetailsHeight, -2f, -detailsTop);
            details.textWrappingMode = TextWrappingModes.Normal;
            details.text = Hint;
        }

        private static void ColumnPlace(RectTransform rect, int column, float top, float height)
        {
            int columns = ShellReadout.TableAngles.Length;
            float share = (1f - RowLabelShare) / columns;
            float left = RowLabelShare + column * share;
            Place(rect, left, 1f, left + share, 1f, 1f, -top - height + 1f, -1f, -top - 1f);
        }

        private static RectTransform Rect(Transform parent, string name)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private TMP_Text Label(Transform parent, string name, float size, TextAlignmentOptions alignment)
        {
            RectTransform rect = Rect(parent, name);
            TextMeshProUGUI text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            text.font = font.font;
            text.fontSharedMaterial = font.fontSharedMaterial;
            text.color = font.color;
            text.fontSize = size;
            text.alignment = alignment;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.richText = true;
            text.raycastTarget = false;
            return text;
        }

        // Anchors (as shares of the parent) and offsets (pixels) of a rectangle.
        private static void Place(RectTransform rect, float minX, float minY, float maxX, float maxY,
                                  float offMinX, float offMinY, float offMaxX, float offMaxY)
        {
            rect.anchorMin = new Vector2(minX, minY);
            rect.anchorMax = new Vector2(maxX, maxY);
            rect.offsetMin = new Vector2(offMinX, offMinY);
            rect.offsetMax = new Vector2(offMaxX, offMaxY);
        }

        // ---- Updating ----

        private void Update()
        {
            try
            {
                string now = Signature();
                if (now != lastSignature)
                {
                    lastSignature = now;
                    computeAt = Time.unscaledTime + Settle;
                }
                UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
                bool dragging = mouse != null && mouse.leftButton.isPressed;
                if (computeAt >= 0f && Time.unscaledTime >= computeAt && !dragging) Recompute();

                Vector2 size = plot.rect.size;
                if (result != null && size.x >= 20f && size.y >= 20f && size != drawnSize) DrawGraph();

                Hover(mouse);
            }
            catch (Exception e)
            {
                ArmorFragmentsPlugin.Log.LogWarning("Shell performance read-out failed: " + e.Message);
                enabled = false;
            }
        }

        private string Signature()
        {
            string s;
            try { s = signature != null ? signature() : ""; }
            catch { s = ""; }
            return s + "|" + ShellReadout.TargetVersion;
        }

        private void Recompute()
        {
            computeAt = -1f;
            lastSignature = Signature();
            try
            {
                result = ShellReadout.Compute(cannonPart);
            }
            catch (Exception e)
            {
                ArmorFragmentsPlugin.Log.LogWarning("Shell performance read-out failed: " + e.Message);
                result = null;
            }
            drawnSize = Vector2.zero;   // redrawn at the next frame's size
            FillTable();
        }

        // ---- The graph ----

        private void DrawGraph()
        {
            Vector2 size = plot.rect.size;
            drawnSize = size;
            int w = Mathf.Clamp(Mathf.RoundToInt(size.x), 20, 2048), h = Mathf.Clamp(Mathf.RoundToInt(size.y), 20, 1024);
            if (texture == null || texture.width != w || texture.height != h)
            {
                if (texture != null) Destroy(texture);
                texture = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                plotImage.texture = texture;
            }

            float most = 0f;
            foreach (float[] line in result.Most) foreach (float v in line) most = Mathf.Max(most, v);
            yMax = Nice(Mathf.Max(most * 1.1f, ShellReadout.TargetMm * 1.2f, 10f));
            vMax = Nice(Mathf.Max(result.Muzzle * 1.05f, 100f));

            Color32[] pixels = new Color32[w * h];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Background;
            for (int k = 1; k < 4; k++) HorizontalLine(pixels, w, h, Mathf.RoundToInt(k * (h - 1) / 4f), Grid, 0);
            int kms = Mathf.RoundToInt(ShellReadout.GraphRange / 500f);
            for (int k = 1; k < kms; k++)
            {
                int x = Mathf.RoundToInt(k * (w - 1) / (float)kms);
                for (int y = 0; y < h; y++) Blend(pixels, w, h, x, y, Grid);
            }

            Polyline(pixels, w, h, result.Speeds, vMax, SpeedColor, 1);
            HorizontalLine(pixels, w, h, Mathf.RoundToInt(ShellReadout.TargetMm / yMax * (h - 1)), TargetColor, 6);
            for (int a = result.Most.Length - 1; a >= 0; a--)
                Polyline(pixels, w, h, result.Most[a], yMax, AngleColors[a], 2);

            texture.SetPixels32(pixels);
            texture.Apply(false);

            yTop.text = yMax.ToString("F0", CultureInfo.InvariantCulture) + " mm";
            yMid.text = (yMax * 0.5f).ToString("F0", CultureInfo.InvariantCulture);
            vTop.text = vMax.ToString("F0", CultureInfo.InvariantCulture) + " m/s";
            vMid.text = (vMax * 0.5f).ToString("F0", CultureInfo.InvariantCulture);
            ShowLegend();
        }

        private void ShowLegend()
        {
            if (result == null)
            {
                legend.text = "No shell to show";
                return;
            }
            legend.text = result.Bursts
                ? "HE: bursts on contact, beats no plate whole. " + Colored("speed", SpeedColor)
                : (result.Hesh ? "Plate scabbed: " : "Plate beaten: ") + Colored("0°", AngleColors[0]) + "  " + Colored("30°", AngleColors[1]) + "  " +
                  Colored("60°", AngleColors[2]) + "  " + Colored("speed", SpeedColor) + "  " + Colored("- - target", TargetColor);
        }

        private void Polyline(Color32[] pixels, int w, int h, float[] values, float max, Color32 color, int thickness)
        {
            int count = values.Length;
            for (int i = 1; i < count; i++)
            {
                float x0 = (i - 1) / (float)(count - 1) * (w - 1), x1 = i / (float)(count - 1) * (w - 1);
                float y0 = Mathf.Clamp01(values[i - 1] / max) * (h - 1), y1 = Mathf.Clamp01(values[i] / max) * (h - 1);
                int steps = Mathf.CeilToInt(Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0)) * 2f) + 1;
                for (int s = 0; s <= steps; s++)
                {
                    float t = s / (float)steps;
                    int x = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t)), y = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
                    for (int dx = 0; dx < thickness; dx++)
                        for (int dy = 0; dy < thickness; dy++)
                            Set(pixels, w, h, x + dx, y + dy, color);
                }
            }
        }

        private static void HorizontalLine(Color32[] pixels, int w, int h, int y, Color32 color, int dash)
        {
            if (y < 0 || y >= h) return;
            for (int x = 0; x < w; x++)
                if (dash <= 0 || (x / dash) % 2 == 0)
                {
                    Blend(pixels, w, h, x, y, color);
                    if (dash > 0) Blend(pixels, w, h, x, y + 1, color);
                }
        }

        private static void Set(Color32[] pixels, int w, int h, int x, int y, Color32 color)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            pixels[y * w + x] = color.a >= 255 ? color : Mix(pixels[y * w + x], color);
        }

        private static void Blend(Color32[] pixels, int w, int h, int x, int y, Color32 color)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            pixels[y * w + x] = Mix(pixels[y * w + x], color);
        }

        private static Color32 Mix(Color32 under, Color32 over)
        {
            float a = over.a / 255f;
            return new Color32((byte)(under.r + (over.r - under.r) * a), (byte)(under.g + (over.g - under.g) * a),
                               (byte)(under.b + (over.b - under.b) * a), (byte)Mathf.Max(under.a, over.a));
        }

        // A round number at or above 'value' for an axis: 1, 2 or 5 times a power of ten (or 2.5 for a closer fit).
        private static float Nice(float value)
        {
            float power = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(Mathf.Max(value, 1e-3f))));
            foreach (float step in new[] { 1f, 1.5f, 2f, 2.5f, 3f, 4f, 5f, 6f, 8f, 10f })
                if (value <= step * power) return step * power;
            return 10f * power;
        }

        private static string Colored(string text, Color32 color)
        {
            return "<color=#" + color.r.ToString("X2") + color.g.ToString("X2") + color.b.ToString("X2") + ">" + text + "</color>";
        }

        // ---- The table ----

        private void FillTable()
        {
            int rows = ShellReadout.TableRanges.Length, columns = ShellReadout.TableAngles.Length;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++)
                {
                    ShellReadout.Cell cell = result != null ? result.Cells[r, c] : null;
                    cellBackgrounds[r, c].color = CellColor(cell, false);
                    cellTexts[r, c].text = CellText(cell);
                }
            hoveredRow = hoveredColumn = -1;
            details.text = result == null ? "No shell to show" : Hint;
        }

        private static string CellText(ShellReadout.Cell cell)
        {
            if (cell == null) return "-";
            string main;
            switch (cell.Kind)
            {
                case ShellReadout.Outcome.Through: main = cell.Kept > 0f ? "Thru " + (cell.Kept * 100f).ToString("F0", CultureInfo.InvariantCulture) + "%" : "Thru"; break;
                case ShellReadout.Outcome.Stopped: main = "Stopped"; break;
                case ShellReadout.Outcome.Ricochet: main = "Ricochet"; break;
                case ShellReadout.Outcome.Glances: main = "Glances"; break;
                default: main = "Bursts"; break;
            }
            if (cell.Shatter >= 0.05f)
                main += "\n<size=85%>shatter " + (cell.Shatter * 100f).ToString("F0", CultureInfo.InvariantCulture) + "%</size>";
            return main;
        }

        private static Color CellColor(ShellReadout.Cell cell, bool hovered)
        {
            Color color = BurstCell;
            if (cell != null)
            {
                switch (cell.Kind)
                {
                    case ShellReadout.Outcome.Through: color = ThroughCell; break;
                    case ShellReadout.Outcome.Stopped: color = StoppedCell; break;
                    case ShellReadout.Outcome.Ricochet: color = RicochetCell; break;
                    case ShellReadout.Outcome.Glances: color = GlanceCell; break;
                }
                // A real chance it shatters tints the cell orange, more the likelier it is.
                if (cell.Shatter >= 0.05f) color = Color.Lerp(color, ShatterTint, 0.15f + 0.45f * Mathf.Clamp01(cell.Shatter));
            }
            if (hovered) color = Color.Lerp(color, Color.white, 0.25f);
            return color;
        }

        // ---- Hover ----

        private void Hover(UnityEngine.InputSystem.Mouse mouse)
        {
            if (mouse == null || result == null) return;
            Vector2 screen = mouse.position.ReadValue();
            Canvas canvas = GetComponentInParent<Canvas>();
            Camera camera = canvas == null || canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.rootCanvas.worldCamera;

            // The graph: a line at the nearest range, and its values in the legend's place.
            Vector2 local;
            if (RectTransformUtility.RectangleContainsScreenPoint(plot, screen, camera) &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(plot, screen, camera, out local))
            {
                Rect area = plot.rect;
                float share = Mathf.Clamp01((local.x - area.xMin) / Mathf.Max(area.width, 1f));
                int i = Mathf.Clamp(Mathf.RoundToInt(share * (result.Ranges.Length - 1)), 0, result.Ranges.Length - 1);
                float x = i / (float)(result.Ranges.Length - 1) * area.width;
                crosshair.gameObject.SetActive(true);
                Place(crosshair, 0f, 0f, 0f, 1f, x, 0f, x + 1f, 0f);
                string text = result.Ranges[i].ToString("F0", CultureInfo.InvariantCulture) + " m  " +
                              Colored(result.Speeds[i].ToString("F0", CultureInfo.InvariantCulture) + " m/s", SpeedColor);
                if (!result.Bursts)
                    for (int a = 0; a < result.Most.Length; a++)
                        text += "  " + Colored(result.Most[a][i].ToString("F0", CultureInfo.InvariantCulture), AngleColors[a]);
                legend.text = text + (result.Bursts ? "" : " mm");
            }
            else if (crosshair.gameObject.activeSelf)
            {
                crosshair.gameObject.SetActive(false);
                ShowLegend();
            }

            // The table: the cell under the mouse, its breakdown below.
            int row = -1, column = -1;
            if (RectTransformUtility.RectangleContainsScreenPoint(table, screen, camera))
            {
                for (int r = 0; r < cellBackgrounds.GetLength(0) && row < 0; r++)
                    for (int c = 0; c < cellBackgrounds.GetLength(1); c++)
                        if (RectTransformUtility.RectangleContainsScreenPoint(cellBackgrounds[r, c].rectTransform, screen, camera))
                        {
                            row = r;
                            column = c;
                            break;
                        }
            }
            if (row == hoveredRow && column == hoveredColumn) return;
            if (hoveredRow >= 0) cellBackgrounds[hoveredRow, hoveredColumn].color = CellColor(result.Cells[hoveredRow, hoveredColumn], false);
            hoveredRow = row;
            hoveredColumn = column;
            if (row >= 0)
            {
                cellBackgrounds[row, column].color = CellColor(result.Cells[row, column], true);
                details.text = result.Cells[row, column].Detail;
            }
            else details.text = Hint;
        }

        private void OnDestroy()
        {
            if (texture != null) Destroy(texture);
        }
    }
}
