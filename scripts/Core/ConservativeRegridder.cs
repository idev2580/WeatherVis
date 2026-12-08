using System;
using System.Collections.Generic;

namespace WeatherVisGodot.Core;

/// <summary>
/// 위경도 격자 사이의 면적 가중 평균(보존적) 격자 변환(A-24). 목표 격자 한 칸 값 = 그 칸과 겹치는
/// 원본 칸들의 값을 겹친 면적으로 가중 평균한 것이다. 위경도 직교 격자라 면적 가중치는
/// 위도 방향(sin 위도 간격)과 경도 방향(경도 간격)의 곱으로 나뉜다. NaN 원본 칸은 빼고
/// 남은 면적으로 정규화하고, 겹치는 값이 하나도 없으면 NaN이다. 좌표는 오름·내림차순 모두 된다.
/// 순수 C#(회귀 하니스가 직접 검사).
/// </summary>
public sealed class ConservativeRegridder
{
    private readonly (int Index, double Weight)[][] _rows; // 목표 행 → (원본 행, 가중치)
    private readonly (int Index, double Weight)[][] _cols; // 목표 열 → (원본 열, 가중치)

    public int SrcH { get; }
    public int SrcW { get; }
    public int DstH => _rows.Length;
    public int DstW => _cols.Length;

    private ConservativeRegridder(int srcH, int srcW, (int, double)[][] rows, (int, double)[][] cols)
    {
        SrcH = srcH; SrcW = srcW; _rows = rows; _cols = cols;
    }

    public static ConservativeRegridder Build(double[] srcLat, double[] srcLon, double[] dstLat, double[] dstLon)
    {
        var sLat = LatBounds(srcLat);
        var dLat = LatBounds(dstLat);
        var rows = new (int, double)[dstLat.Length][];
        for (int i = 0; i < dstLat.Length; i++)
        {
            var list = new List<(int, double)>();
            for (int a = 0; a < srcLat.Length; a++)
            {
                double w = Overlap(dLat[i].Lo, dLat[i].Hi, sLat[a].Lo, sLat[a].Hi);
                if (w > 0) list.Add((a, w));
            }
            rows[i] = list.ToArray();
        }
        var sLon = LonBounds(srcLon);
        var dLon = LonBounds(dstLon);
        var cols = new (int, double)[dstLon.Length][];
        for (int j = 0; j < dstLon.Length; j++)
        {
            var list = new List<(int, double)>();
            for (int b = 0; b < srcLon.Length; b++)
            {
                double w = 0;
                for (int k = -1; k <= 1; k++) // 경도는 360도 주기
                    w += Overlap(dLon[j].Lo, dLon[j].Hi, sLon[b].Lo + 360 * k, sLon[b].Hi + 360 * k);
                if (w > 0) list.Add((b, w));
            }
            cols[j] = list.ToArray();
        }
        return new ConservativeRegridder(srcLat.Length, srcLon.Length, rows, cols);
    }

    /// <summary>원본 [SrcH, SrcW] 격자를 목표 [DstH, DstW] 격자로 옮긴다.</summary>
    public void Apply(ReadOnlySpan<float> src, Span<float> dst)
    {
        if (src.Length < SrcH * SrcW || dst.Length < DstH * DstW)
            throw new ArgumentException("Regrid buffer is smaller than the grid.");
        for (int i = 0; i < DstH; i++)
        {
            var rw = _rows[i];
            for (int j = 0; j < DstW; j++)
            {
                var cw = _cols[j];
                double sum = 0, wsum = 0;
                foreach (var (a, wa) in rw)
                {
                    int rowBase = a * SrcW;
                    foreach (var (b, wb) in cw)
                    {
                        float v = src[rowBase + b];
                        if (float.IsNaN(v)) continue;
                        double w = wa * wb;
                        sum += w * v;
                        wsum += w;
                    }
                }
                dst[i * DstW + j] = wsum > 0 ? (float)(sum / wsum) : float.NaN;
            }
        }
    }

    private static double Overlap(double lo1, double hi1, double lo2, double hi2) =>
        Math.Max(0, Math.Min(hi1, hi2) - Math.Max(lo1, lo2));

    /// <summary>위도 칸 경계를 sin(위도) 공간으로(면적 비례). 양 끝은 ±90도로 자른다.</summary>
    private static (double Lo, double Hi)[] LatBounds(double[] lat)
    {
        var edges = Edges(lat);
        var r = new (double, double)[lat.Length];
        for (int i = 0; i < lat.Length; i++)
        {
            double a = Math.Clamp(edges[i], -90, 90), b = Math.Clamp(edges[i + 1], -90, 90);
            double sa = Math.Sin(a * Math.PI / 180), sb = Math.Sin(b * Math.PI / 180);
            r[i] = (Math.Min(sa, sb), Math.Max(sa, sb));
        }
        return r;
    }

    private static (double Lo, double Hi)[] LonBounds(double[] lon)
    {
        var edges = Edges(lon);
        var r = new (double, double)[lon.Length];
        for (int i = 0; i < lon.Length; i++)
            r[i] = (Math.Min(edges[i], edges[i + 1]), Math.Max(edges[i], edges[i + 1]));
        return r;
    }

    /// <summary>칸 중심 좌표 → 칸 경계(이웃 중점, 양 끝은 반 칸 연장). 점 하나면 폭 1.</summary>
    private static double[] Edges(double[] c)
    {
        int n = c.Length;
        var e = new double[n + 1];
        if (n == 1) { e[0] = c[0] - 0.5; e[1] = c[0] + 0.5; return e; }
        for (int i = 1; i < n; i++) e[i] = (c[i - 1] + c[i]) / 2;
        e[0] = c[0] - (c[1] - c[0]) / 2;
        e[n] = c[n - 1] + (c[n - 1] - c[n - 2]) / 2;
        return e;
    }
}
