using System;
using System.Collections.Generic;
using SoraFlightLab.Geo;

namespace SoraFlightLab.Evtol
{
    /// Mean wind around buildings, precomputed for one direction and a unit reference speed.
    ///
    /// A diagnostic solver in the manner of Roeckle (1990), as used by QUIC-URB: a power-law
    /// inflow, empirical zones per building (upwind displacement, cavity, far wake, rooftop
    /// recirculation) and street canyons where one cavity meets the next building, then a
    /// variational correction that makes the field divergence free around the solids. Speeds scale
    /// linearly, so one field per direction serves every wind speed.
    public sealed class UrbanWindField
    {
        public readonly int nx, ny, nz; public readonly double d, x0, z0;
        public readonly double fromDeg, exponent;
        readonly float[] u, v, w; // face centred: u on x faces, v on y (up) faces, w on z faces
        readonly bool[] solid;
        readonly float[] shear;   // turbulence production, relative to the reference speed
        public double maxDivergenceBefore, maxDivergenceAfter; public int iterations;

        int C(int i, int j, int k) => i + nx * (j + ny * k);
        int U(int i, int j, int k) => i + (nx + 1) * (j + ny * k);
        int V(int i, int j, int k) => i + nx * (j + (ny + 1) * k);
        int W(int i, int j, int k) => i + nx * (j + ny * k);

        public UrbanWindField(CityModel city, double from, double shearExponent, double cell = 10, double top = 380)
        {
            d = cell; fromDeg = from; exponent = shearExponent;
            // Heights here are above the ground, so the city must be the flat one, not OnGround.
            double half = Math.Min(city.data.halfSize, city.data.windHalf);
            nx = nz = (int)Math.Ceiling(2 * half / d); ny = (int)Math.Ceiling(top / d); x0 = z0 = -half;
            u = new float[(nx + 1) * ny * nz]; v = new float[nx * (ny + 1) * nz]; w = new float[nx * ny * (nz + 1)];
            solid = new bool[nx * ny * nz]; shear = new float[nx * ny * nz];
            double a = (from + 180) * Num.Deg, dx = Math.Sin(a), dz = Math.Cos(a); // where the wind goes
            var cu = new float[solid.Length]; var cw = new float[solid.Length]; var cv = new float[solid.Length];
            var profile = new double[ny];
            for (int j = 0; j < ny; j++) profile[j] = Profile((j + 0.5) * d, exponent);

            for (int k = 0; k < nz; k++) for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++)
            {
                int c = C(i, j, k); cu[c] = (float)(profile[j] * dx); cw[c] = (float)(profile[j] * dz);
                solid[c] = city.Solid(x0 + (i + 0.5) * d, (j + 0.5) * d, z0 + (k + 0.5) * d);
            }
            // Low to high, so a tall building's zones win over those of its small neighbours.
            var order = new List<Building>(city.data.buildings);
            order.RemoveAll(b => b.x.Count < 3 || b.height < d || b.bottom > d || b.maxX < -half || b.minX > half || b.maxZ < -half || b.minZ > half);
            order.Sort((p, q) => p.height.CompareTo(q.height));
            foreach (Building b in order) Zones(b, dx, dz, profile, cu, cv, cw);

            // Cell values to faces, no flow through walls.
            for (int k = 0; k < nz; k++) for (int j = 0; j < ny; j++) for (int i = 0; i <= nx; i++)
            {
                int l = C(Math.Max(i - 1, 0), j, k), r = C(Math.Min(i, nx - 1), j, k);
                u[U(i, j, k)] = solid[l] || solid[r] ? 0 : 0.5f * (cu[l] + cu[r]);
            }
            for (int k = 0; k <= nz; k++) for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++)
            {
                int l = C(i, j, Math.Max(k - 1, 0)), r = C(i, j, Math.Min(k, nz - 1));
                w[W(i, j, k)] = solid[l] || solid[r] ? 0 : 0.5f * (cw[l] + cw[r]);
            }
            for (int k = 0; k < nz; k++) for (int j = 1; j < ny; j++) for (int i = 0; i < nx; i++)
            {
                int l = C(i, j - 1, k), r = C(i, j, k);
                v[V(i, j, k)] = solid[l] || solid[r] ? 0 : 0.5f * (cv[l] + cv[r]);
            }
            Project();
            MarkShear(profile);
        }

        public static double Profile(double h, double exponent) => Math.Pow(Math.Max(Math.Min(h, 450), 1) / 10, exponent);

        void Zones(Building b, double dx, double dz, double[] profile, float[] cu, float[] cv, float[] cw)
        {
            // Extent of the footprint along (s) and across (t) the wind.
            double s0 = 1e9, s1 = -1e9, t0 = 1e9, t1 = -1e9;
            for (int i = 0; i < b.x.Count; i++)
            {
                double s = b.x[i] * dx + b.z[i] * dz, t = b.x[i] * dz - b.z[i] * dx;
                s0 = Math.Min(s0, s); s1 = Math.Max(s1, s); t0 = Math.Min(t0, t); t1 = Math.Max(t1, t);
            }
            double L = s1 - s0, Wd = t1 - t0, H = b.Top, tc = 0.5 * (t0 + t1);
            double lh = Num.Clamp(L / H, 0.3, 3), wh = Wd / H;
            double lf = 1.5 * Wd / (1 + 0.8 * wh);                                 // displacement zone
            double lr = 1.8 * Wd / (Math.Pow(lh, 0.3) * (1 + 0.24 * wh));          // cavity
            double scale = Math.Pow(Math.Min(Wd, H), 0.67) * Math.Pow(Math.Max(Wd, H), 0.33);
            double lc = 0.9 * scale, hc = 0.22 * scale;                            // rooftop recirculation
            double uh = Profile(H, exponent), reach = Math.Max(lf, 3 * lr) + 2 * d;
            double cx = 0.5 * (s0 + s1) * dx + tc * dz, cz = 0.5 * (s0 + s1) * dz - tc * dx, rad = 0.5 * L + reach + Wd;
            int i0 = Math.Max(0, (int)((cx - rad - x0) / d)), i1 = Math.Min(nx - 1, (int)((cx + rad - x0) / d));
            int k0 = Math.Max(0, (int)((cz - rad - z0) / d)), k1 = Math.Min(nz - 1, (int)((cz + rad - z0) / d));
            int j1 = Math.Min(ny - 1, (int)((H + hc) / d));
            for (int k = k0; k <= k1; k++) for (int i = i0; i <= i1; i++)
            {
                double x = x0 + (i + 0.5) * d, z = z0 + (k + 0.5) * d, s = x * dx + z * dz, t = (x * dz - z * dx - tc) / (0.5 * Wd);
                if (Math.Abs(t) >= 1) continue;
                double across = Math.Sqrt(1 - t * t);
                for (int j = 0; j <= j1; j++)
                {
                    int c = C(i, j, k); if (solid[c]) continue;
                    double y = (j + 0.5) * d, along = double.NaN, up = 0;
                    if (y > H)
                    {
                        // Separated layer over the roof, reversed near the surface.
                        double q = s - s0; if (q < 0 || q > Math.Min(L, lc)) continue;
                        double depth = hc * Math.Sqrt(Math.Max(0, 1 - Math.Pow(2 * q / lc - 1, 2)));
                        if (depth < 0.5 * d && y - H < 0.6 * d) depth = 0.5 * d;
                        if (y - H < depth) along = -0.5 * uh * (1 - (y - H) / depth) + 0.6 * uh * (y - H) / depth;
                    }
                    else if (s < s0)
                    {
                        double e = lf * across * Math.Sqrt(Math.Max(0, 1 - Math.Pow(y / (0.6 * H), 2)));
                        if (s0 - s < e) along = 0.25 * profile[j];
                    }
                    else if (s > s1)
                    {
                        double shape = across * Math.Sqrt(Math.Max(0, 1 - Math.Pow(y / H, 2))), dn = lr * shape, q = s - s1;
                        if (q < dn)
                        {
                            along = -uh * Math.Pow(1 - q / Math.Max(dn, 1e-3), 2);
                            // A second building inside the cavity makes a street canyon: a roller
                            // across the street with flow down its far wall and up the near one.
                            double gap = Gap(s1, tc + t * 0.5 * Wd, y, dx, dz, dn);
                            if (gap > d) { double g = Num.Clamp(q / gap, 0, 1); along = -uh * 4 * g * (1 - g); up = -0.5 * uh * Math.Abs(1 - 2 * g) * (2 * g - 1); }
                        }
                        else if (q < 3 * dn)
                        {
                            along = profile[j] * (1 - Math.Pow(dn / q, 1.5));
                            // Keep the slower of two overlapping wakes.
                            double now = cu[c] * dx + cw[c] * dz; if (now < along) continue;
                        }
                    }
                    if (double.IsNaN(along)) continue;
                    cu[c] = (float)(along * dx); cw[c] = (float)(along * dz); cv[c] = (float)up;
                }
            }
        }

        double Gap(double s1, double t, double y, double dx, double dz, double max)
        {
            for (double q = d; q < max; q += d)
            {
                double s = s1 + q, x = s * dx + t * dz, z = s * dz - t * dx;
                int i = (int)((x - x0) / d), j = (int)(y / d), k = (int)((z - z0) / d);
                if (i < 0 || k < 0 || i >= nx || k >= nz) return 0;
                if (solid[C(i, j, k)]) return q;
            }
            return 0;
        }

        double Divergence(int i, int j, int k) => u[U(i + 1, j, k)] - u[U(i, j, k)] + v[V(i, j + 1, k)] - v[V(i, j, k)] + w[W(i, j, k + 1)] - w[W(i, j, k)];

        double MaxDivergence()
        {
            double m = 0;
            for (int k = 0; k < nz; k++) for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) if (!solid[C(i, j, k)]) m = Math.Max(m, Math.Abs(Divergence(i, j, k)));
            return m;
        }

        /// Smallest change that conserves mass: Poisson equation for the multiplier, open sides and
        /// top, closed walls and ground, by red-black over-relaxation.
        void Project()
        {
            maxDivergenceBefore = MaxDivergence();
            var p = new float[solid.Length]; var rhs = new float[solid.Length]; var inv = new float[solid.Length];
            for (int k = 0; k < nz; k++) for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++)
            {
                int c = C(i, j, k); if (solid[c]) continue;
                rhs[c] = (float)Divergence(i, j, k);
                int n = 0;
                if (i == 0 || !solid[c - 1]) n++; if (i == nx - 1 || !solid[c + 1]) n++;
                if (j > 0 && !solid[c - nx]) n++; if (j == ny - 1 || !solid[c + nx]) n++;
                if (k == 0 || !solid[c - nx * ny]) n++; if (k == nz - 1 || !solid[c + nx * ny]) n++;
                inv[c] = n > 0 ? 1f / n : 0;
            }
            const float over = 1.86f; int sy = nx, sz = nx * ny;
            for (iterations = 0; iterations < 220; iterations++)
            {
                float worst = 0;
                for (int color = 0; color < 2; color++)
                    for (int k = 0; k < nz; k++) for (int j = 0; j < ny; j++) for (int i = (j + k + color) & 1; i < nx; i += 2)
                    {
                        int c = C(i, j, k); if (inv[c] == 0) continue;
                        // Solid neighbours hold p = 0 but are not in the count, so they drop out.
                        float s = 0;
                        if (i > 0) s += p[c - 1]; if (i < nx - 1) s += p[c + 1];
                        if (j > 0) s += p[c - sy]; if (j < ny - 1) s += p[c + sy];
                        if (k > 0) s += p[c - sz]; if (k < nz - 1) s += p[c + sz];
                        float dp = over * ((s - rhs[c]) * inv[c] - p[c]);
                        p[c] += dp; if (dp < 0) dp = -dp; if (dp > worst) worst = dp;
                    }
                if (worst < 4e-4f) break;
            }
            for (int k = 0; k < nz; k++) for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++)
            {
                int c = C(i, j, k); if (solid[c]) continue; float pc = p[c];
                if (i == 0) u[U(0, j, k)] -= pc; if (k == 0) w[W(i, j, 0)] -= pc;
                if (i == nx - 1) u[U(nx, j, k)] += pc; else if (!solid[c + 1]) u[U(i + 1, j, k)] -= p[c + 1] - pc;
                if (j == ny - 1) v[V(i, ny, k)] += pc; else if (!solid[c + sy]) v[V(i, j + 1, k)] -= p[c + sy] - pc;
                if (k == nz - 1) w[W(i, j, nz)] += pc; else if (!solid[c + sz]) w[W(i, j, k + 1)] -= p[c + sz] - pc;
            }
            maxDivergenceAfter = MaxDivergence();
        }

        /// Extra turbulence where the field shears more than the open profile: wakes and roof edges.
        void MarkShear(double[] profile)
        {
            for (int k = 1; k < nz - 1; k++) for (int j = 0; j < ny; j++) for (int i = 1; i < nx - 1; i++)
            {
                int c = C(i, j, k); if (solid[c]) continue;
                double sp = Cell(i, j, k).Magnitude, g = 0;
                g = Math.Max(g, Math.Abs(Cell(i + 1, j, k).Magnitude - sp)); g = Math.Max(g, Math.Abs(Cell(i - 1, j, k).Magnitude - sp));
                g = Math.Max(g, Math.Abs(Cell(i, j, k + 1).Magnitude - sp)); g = Math.Max(g, Math.Abs(Cell(i, j, k - 1).Magnitude - sp));
                shear[c] = (float)Num.Clamp(0.45 * g + 0.20 * Math.Max(0, profile[j] - sp), 0, 0.6);
            }
        }

        Double3 Cell(int i, int j, int k) => new Double3(0.5 * (u[U(i, j, k)] + u[U(i + 1, j, k)]), 0.5 * (v[V(i, j, k)] + v[V(i, j + 1, k)]), 0.5 * (w[W(i, j, k)] + w[W(i, j, k + 1)]));

        /// Mean velocity and extra turbulence for unit reference speed; false outside the domain.
        public bool Sample(Double3 p, out Double3 vel, out double extra)
        {
            double fx = (p.x - x0) / d - 0.5, fy = p.y / d - 0.5, fz = (p.z - z0) / d - 0.5;
            vel = Double3.Zero; extra = 0;
            if (fx < 0 || fz < 0 || fx >= nx - 1 || fz >= nz - 1 || fy >= ny - 1) return false;
            if (fy < 0) fy = 0;
            int i = (int)fx, j = (int)fy, k = (int)fz; double a = fx - i, b = fy - j, c = fz - k;
            for (int n = 0; n < 8; n++)
            {
                int ii = i + (n & 1), jj = j + (n >> 1 & 1), kk = k + (n >> 2);
                double q = ((n & 1) == 1 ? a : 1 - a) * ((n >> 1 & 1) == 1 ? b : 1 - b) * (n >> 2 == 1 ? c : 1 - c);
                vel += Cell(ii, jj, kk) * q; extra += shear[C(ii, jj, kk)] * q;
            }
            // Blend into the open profile at the edge, so entering the city is not a step.
            double edge = Math.Min(Math.Min(fx, nx - 1 - fx), Math.Min(fz, nz - 1 - fz)) * d, t = Num.Smooth(0, 60, edge) * Num.Smooth(0, 40, (ny - 1 - fy) * d);
            double ang = (fromDeg + 180) * Num.Deg, pr = Profile(p.y, exponent);
            vel = vel * t + new Double3(Math.Sin(ang) * pr, 0, Math.Cos(ang) * pr) * (1 - t); extra *= t;
            return true;
        }
    }

    /// Frozen turbulence: a sum of random Fourier modes with a von Karman energy spectrum, each
    /// perpendicular to its wave vector so the field is divergence free, carried by the mean wind.
    /// Points a wingspan apart see different but correctly correlated gusts.
    public sealed class Turbulence
    {
        const int N = 28;
        readonly double[] kx = new double[N], ky = new double[N], kz = new double[N], ax = new double[N], ay = new double[N], az = new double[N], ph = new double[N];
        readonly Double3 drift;

        public Turbulence(int seed, Double3 meanWind, double lengthScale = 90)
        {
            var rng = new Random(seed); drift = meanWind;
            double lo = 2 * Math.PI / 600, hi = 2 * Math.PI / 6, sum = 0; var e = new double[N];
            for (int i = 0; i < N; i++)
            {
                double a = lo * Math.Pow(hi / lo, (double)i / N), b = lo * Math.Pow(hi / lo, (i + 1.0) / N), k = Math.Sqrt(a * b), kl = k * lengthScale;
                e[i] = Math.Pow(kl, 4) / Math.Pow(1 + kl * kl, 17.0 / 6) * (b - a); sum += e[i];
                Double3 n = Unit(rng), t = Unit(rng), p = Double3.Cross(n, t).Normalized;
                kx[i] = n.x * k; ky[i] = n.y * k; kz[i] = n.z * k; ax[i] = p.x; ay[i] = p.y; az[i] = p.z; ph[i] = 2 * Math.PI * rng.NextDouble();
            }
            // Unit variance per component on average: three components share the total of 3.
            for (int i = 0; i < N; i++) { double amp = Math.Sqrt(2 * 3 * e[i] / sum); ax[i] *= amp; ay[i] *= amp; az[i] *= amp; }
        }

        static Double3 Unit(Random r) { double z = 2 * r.NextDouble() - 1, a = 2 * Math.PI * r.NextDouble(), s = Math.Sqrt(1 - z * z); return new Double3(s * Math.Cos(a), z, s * Math.Sin(a)); }

        public Double3 Sample(Double3 p, double t)
        {
            double x = p.x - drift.x * t, y = p.y, z = p.z - drift.z * t, sx = 0, sy = 0, sz = 0;
            for (int i = 0; i < N; i++) { double c = Math.Cos(kx[i] * x + ky[i] * y + kz[i] * z + ph[i]); sx += ax[i] * c; sy += ay[i] * c; sz += az[i] * c; }
            return new Double3(sx, sy, sz);
        }
    }

    /// Wind, roofs and walls for a flight. City and field are shared and read only.
    public sealed class FlightEnvironment : IEnvironment
    {
        readonly CityModel city; readonly GroundGrid ground; readonly UrbanWindField field; readonly WindSettings ws; readonly Turbulence gusts; readonly double dx, dz;

        public FlightEnvironment(WindSettings w, CityModel c, UrbanWindField f, int seed, GroundGrid g = null)
        {
            ws = w; city = c; ground = g ?? c?.ground; field = w.buildings ? f : null;
            double a = (w.fromDeg + 180) * Num.Deg; dx = Math.Sin(a); dz = Math.Cos(a);
            double u = w.speed * UrbanWindField.Profile(80, w.shearExponent);
            gusts = new Turbulence(seed * 31 + 5, new Double3(dx * u, 0, dz * u));
        }

        public Double3 Wind(Double3 p, double t)
        {
            if (ws.speed <= 0) return Double3.Zero;
            double extra = 0; Double3 m, q = p; if (ground != null) q.y = Math.Max(p.y - ground.At(p.x, p.z), 0);
            if (field == null || !field.Sample(q, out m, out extra)) { double pr = UrbanWindField.Profile(q.y, ws.shearExponent); m = new Double3(dx * pr, 0, dz * pr); }
            // Gust strength falls only slowly with height, so intensity drops as the mean grows.
            double sigma = Math.Sqrt(ws.turbulence * ws.turbulence + extra * extra);
            return m * ws.speed + gusts.Sample(p, t) * (sigma * ws.speed);
        }

        public double SurfaceBelow(Double3 p) => Math.Max(ground == null ? city == null ? 0 : double.MinValue : ground.At(p.x, p.z), city == null ? double.MinValue : city.SurfaceBelow(p.x, p.y, p.z));

        public bool Collides(Double3 p, double r)
        {
            if (city == null) return false;
            double y = p.y - 0.4;
            return city.Solid(p.x, y, p.z) || city.Solid(p.x + r, y, p.z) || city.Solid(p.x - r, y, p.z) || city.Solid(p.x, y, p.z + r) || city.Solid(p.x, y, p.z - r);
        }
    }
}
