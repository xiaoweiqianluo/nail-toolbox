using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Nail.Services
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MeshWarpVertex
    {
        public Vector2 Position;
        public Vector2 TexCoord;
    }

    internal static class MeshWarpGeometry
    {
        public const int Columns = 4;
        public const int Rows = 4;
        public const int Subdivisions = 6;
        public const int FineColumns = (Columns - 1) * Subdivisions + 1;
        public const int FineRows = (Rows - 1) * Subdivisions + 1;
        public const int VertexCount = (FineColumns - 1) * (FineRows - 1) * 6;

        public static PointF[] CreateRegularGrid(Rectangle bounds)
        {
            var points = new PointF[Columns * Rows];
            for (int row = 0; row < Rows; row++)
            {
                for (int column = 0; column < Columns; column++)
                {
                    float x = bounds.Width * (column / (float)(Columns - 1));
                    float y = bounds.Height * (row / (float)(Rows - 1));
                    points[row * Columns + column] = new PointF(x, y);
                }
            }

            return points;
        }

        public static MeshWarpVertex[] BuildVertices(
            IReadOnlyList<PointF> controlPoints,
            Point targetOrigin,
            Rectangle virtualScreen)
        {
            var grid = new Vector2[FineColumns * FineRows];
            for (int gy = 0; gy < FineRows; gy++)
            {
                float fy = gy / (float)Subdivisions;
                int row = Math.Min((int)fy, Rows - 2);
                float ty = fy - row;
                for (int gx = 0; gx < FineColumns; gx++)
                {
                    float fx = gx / (float)Subdivisions;
                    int column = Math.Min((int)fx, Columns - 2);
                    float tx = fx - column;

                    Vector2 p00 = ToVector(controlPoints[row * Columns + column]);
                    Vector2 p10 = ToVector(controlPoints[row * Columns + column + 1]);
                    Vector2 p01 = ToVector(controlPoints[(row + 1) * Columns + column]);
                    Vector2 p11 = ToVector(controlPoints[(row + 1) * Columns + column + 1]);
                    grid[gy * FineColumns + gx] = Vector2.Lerp(
                        Vector2.Lerp(p00, p10, tx),
                        Vector2.Lerp(p01, p11, tx),
                        ty);
                }
            }

            var vertices = new MeshWarpVertex[VertexCount];
            int index = 0;
            for (int gy = 0; gy < FineRows - 1; gy++)
            {
                for (int gx = 0; gx < FineColumns - 1; gx++)
                {
                    int i00 = gy * FineColumns + gx;
                    int i10 = i00 + 1;
                    int i01 = i00 + FineColumns;
                    int i11 = i01 + 1;
                    AddTriangle(vertices, ref index, grid, targetOrigin, virtualScreen, i00, i10, i01);
                    AddTriangle(vertices, ref index, grid, targetOrigin, virtualScreen, i10, i11, i01);
                }
            }

            return vertices;
        }

        private static void AddTriangle(
            MeshWarpVertex[] vertices,
            ref int index,
            Vector2[] grid,
            Point targetOrigin,
            Rectangle virtualScreen,
            int a,
            int b,
            int c)
        {
            AddVertex(vertices, ref index, grid, targetOrigin, virtualScreen, a);
            AddVertex(vertices, ref index, grid, targetOrigin, virtualScreen, b);
            AddVertex(vertices, ref index, grid, targetOrigin, virtualScreen, c);
        }

        private static void AddVertex(
            MeshWarpVertex[] vertices,
            ref int index,
            Vector2[] grid,
            Point targetOrigin,
            Rectangle virtualScreen,
            int gridIndex)
        {
            Vector2 local = grid[gridIndex];
            double screenX = targetOrigin.X + local.X;
            double screenY = targetOrigin.Y + local.Y;
            float ndcX = (float)(((screenX - virtualScreen.Left) / virtualScreen.Width) * 2.0 - 1.0);
            float ndcY = (float)(1.0 - ((screenY - virtualScreen.Top) / virtualScreen.Height) * 2.0);
            int gx = gridIndex % FineColumns;
            int gy = gridIndex / FineColumns;
            vertices[index++] = new MeshWarpVertex
            {
                Position = new Vector2(ndcX, ndcY),
                TexCoord = new Vector2(gx / (float)(FineColumns - 1), gy / (float)(FineRows - 1)),
            };
        }

        private static Vector2 ToVector(PointF point)
        {
            return new Vector2(point.X, point.Y);
        }
    }
}
