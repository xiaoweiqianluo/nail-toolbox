using System;
using System.Collections.Generic;
using System.Numerics;

namespace Nail.Services
{
    public readonly record struct CutLine(Vector2 Start, Vector2 End)
    {
        public Vector2 Direction => End - Start;

        public float Length => Direction.Length();

        public bool IsValid => Length > 0.01f;

        public float Side(float x, float y)
        {
            Vector2 direction = Direction;
            return direction.X * (y - Start.Y) - direction.Y * (x - Start.X);
        }
    }

    public sealed class CutPiece
    {
        public CutPiece(Vector2[] points, Vector2 offset)
        {
            Points = points;
            Offset = offset;
        }

        public Vector2[] Points { get; }
        public Vector2 Offset { get; }

        public float MinX => GetMinX();
        public float MinY => GetMinY();
        public float MaxX => GetMaxX();
        public float MaxY => GetMaxY();

        private float GetMinX()
        {
            float value = float.MaxValue;
            foreach (Vector2 point in Points)
            {
                value = Math.Min(value, point.X);
            }

            return value;
        }

        private float GetMinY()
        {
            float value = float.MaxValue;
            foreach (Vector2 point in Points)
            {
                value = Math.Min(value, point.Y);
            }

            return value;
        }

        private float GetMaxX()
        {
            float value = float.MinValue;
            foreach (Vector2 point in Points)
            {
                value = Math.Max(value, point.X);
            }

            return value;
        }

        private float GetMaxY()
        {
            float value = float.MinValue;
            foreach (Vector2 point in Points)
            {
                value = Math.Max(value, point.Y);
            }

            return value;
        }
    }

    public sealed class CutResult
    {
        public CutResult(bool success, List<CutPiece> pieces, string? error)
        {
            Success = success;
            Pieces = pieces;
            Error = error;
        }

        public bool Success { get; }
        public List<CutPiece> Pieces { get; }
        public string? Error { get; }
    }

    public static class PolygonCutter
    {
        private const float MinimumArea = 64f;
        private const float GeometryEpsilon = 0.01f;
        private const int MaximumPieces = 64;

        public static CutResult Cut(
            float width,
            float height,
            IReadOnlyList<CutLine> lines,
            float separation)
        {
            if (width <= 1 || height <= 1)
            {
                return new CutResult(false, new List<CutPiece>(), "窗口尺寸过小。");
            }

            var polygons = new List<List<Vector2>>
            {
                new List<Vector2>
                {
                    new Vector2(0, 0),
                    new Vector2(width, 0),
                    new Vector2(width, height),
                    new Vector2(0, height),
                },
            };
            var activeLines = new List<CutLine>();

            foreach (CutLine line in lines)
            {
                if (!line.IsValid)
                {
                    continue;
                }

                var next = new List<List<Vector2>>();
                bool splitByLine = false;
                foreach (List<Vector2> polygon in polygons)
                {
                    List<Vector2> positive = Clip(polygon, line, true);
                    List<Vector2> negative = Clip(polygon, line, false);
                    float positiveArea = Math.Abs(Area(positive));
                    float negativeArea = Math.Abs(Area(negative));

                    if (positiveArea >= MinimumArea && negativeArea >= MinimumArea)
                    {
                        next.Add(positive);
                        next.Add(negative);
                        splitByLine = true;
                    }
                    else
                    {
                        next.Add(polygon);
                    }
                }

                polygons = next;
                if (splitByLine)
                {
                    activeLines.Add(line);
                }

                if (polygons.Count > MaximumPieces)
                {
                    return new CutResult(false, new List<CutPiece>(), "碎块数量过多，请减少裁切线。");
                }
            }

            var pieces = new List<CutPiece>();
            foreach (List<Vector2> polygon in polygons)
            {
                float area = Math.Abs(Area(polygon));
                if (area < MinimumArea)
                {
                    return new CutResult(false, new List<CutPiece>(), "有一条裁切线产生了过小的区域。");
                }

                Vector2 centre = Centroid(polygon);
                Vector2 offset = ComputeOffset(polygon, centre, activeLines, width, height, separation);
                pieces.Add(new CutPiece(polygon.ToArray(), offset));
            }

            return new CutResult(true, pieces, null);
        }

        public static bool ClipLineToRect(
            CutLine line,
            float width,
            float height,
            out Vector2 start,
            out Vector2 end)
        {
            start = default;
            end = default;
            if (!line.IsValid)
            {
                return false;
            }

            Vector2 d = line.Direction;
            float tMin = 0f;
            float tMax = 1f;
            if (!ClipAxis(line.Start.X, d.X, width, ref tMin, ref tMax)
                || !ClipAxis(line.Start.Y, d.Y, height, ref tMin, ref tMax))
            {
                return false;
            }

            start = line.Start + d * tMin;
            end = line.Start + d * tMax;
            return (end - start).LengthSquared() > 0.01f;
        }

        private static bool ClipAxis(float start, float direction, float max, ref float tMin, ref float tMax)
        {
            if (Math.Abs(direction) < 0.00001f)
            {
                return start >= 0 && start <= max;
            }

            float t1 = (0 - start) / direction;
            float t2 = (max - start) / direction;
            if (t1 > t2)
            {
                (t1, t2) = (t2, t1);
            }

            tMin = Math.Max(tMin, t1);
            tMax = Math.Min(tMax, t2);
            return tMin <= tMax;
        }

        private static List<Vector2> Clip(List<Vector2> polygon, CutLine line, bool keepPositive)
        {
            var result = new List<Vector2>();
            if (polygon.Count == 0)
            {
                return result;
            }

            Vector2 previous = polygon[polygon.Count - 1];
            float previousSide = line.Side(previous.X, previous.Y);
            bool previousInside = keepPositive
                ? previousSide >= -GeometryEpsilon
                : previousSide <= GeometryEpsilon;

            foreach (Vector2 current in polygon)
            {
                float currentSide = line.Side(current.X, current.Y);
                bool currentInside = keepPositive
                    ? currentSide >= -GeometryEpsilon
                    : currentSide <= GeometryEpsilon;

                if (currentInside != previousInside)
                {
                    float denominator = previousSide - currentSide;
                    if (Math.Abs(denominator) > 0.00001f)
                    {
                        float t = previousSide / denominator;
                        result.Add(Vector2.Lerp(previous, current, t));
                    }
                }

                if (currentInside)
                {
                    result.Add(current);
                }

                previous = current;
                previousSide = currentSide;
                previousInside = currentInside;
            }

            return result;
        }

        private static float Area(List<Vector2> polygon)
        {
            if (polygon.Count < 3)
            {
                return 0;
            }

            float area = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Count];
                area += a.X * b.Y - b.X * a.Y;
            }

            return area * 0.5f;
        }

        private static Vector2 Centroid(List<Vector2> polygon)
        {
            Vector2 sum = Vector2.Zero;
            foreach (Vector2 point in polygon)
            {
                sum += point;
            }

            return sum / Math.Max(1, polygon.Count);
        }

        private static Vector2 ComputeOffset(
            List<Vector2> polygon,
            Vector2 centroid,
            IReadOnlyList<CutLine> lines,
            float width,
            float height,
            float separation)
        {
            Vector2 outward = Vector2.Zero;
            foreach (CutLine line in lines)
            {
                if (!line.IsValid)
                {
                    continue;
                }

                bool hasEdgeOnLine = false;
                for (int i = 0; i < polygon.Count; i++)
                {
                    Vector2 a = polygon[i];
                    Vector2 b = polygon[(i + 1) % polygon.Count];
                    if (Math.Abs(line.Side(a.X, a.Y)) <= 0.5f
                        && Math.Abs(line.Side(b.X, b.Y)) <= 0.5f)
                    {
                        hasEdgeOnLine = true;
                        break;
                    }
                }

                if (!hasEdgeOnLine)
                {
                    continue;
                }

                float side = line.Side(centroid.X, centroid.Y);
                Vector2 normal = Vector2.Normalize(new Vector2(-line.Direction.Y, line.Direction.X));
                outward += side >= 0 ? normal : -normal;
            }

            if (outward.LengthSquared() < 0.0001f)
            {
                outward = centroid - new Vector2(width / 2f, height / 2f);
            }

            if (outward.LengthSquared() < 0.0001f)
            {
                return Vector2.Zero;
            }

            outward = Vector2.Normalize(outward);
            return outward * separation;
        }
    }
}
