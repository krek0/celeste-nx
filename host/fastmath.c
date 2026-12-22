// Sine, cosine and remainders: the C library's versions take up to 3 ms of a picture in rooms full of waves and
// turned images, most of it to bring the angle near zero, one careful step after the other.
// The compiler knows how to do these steps at once on this processor. Rare cases go to the usual versions.
#include <math.h>
#include <stdint.h>
#include <string.h>

double __real_sin(double x);
double __real_cos(double x);
double __real_fmod(double x, double y);
float __real_fmodf(float x, float y);

static inline uint64_t bits(double x) { uint64_t u; memcpy(&u, &x, 8); return u; }
static inline double real(uint64_t u) { double x; memcpy(&x, &u, 8); return x; }
static inline uint32_t bitsf(float x) { uint32_t u; memcpy(&u, &x, 4); return u; }
static inline float realf(uint32_t u) { float x; memcpy(&x, &u, 4); return x; }

// The polynomials of fdlibm's __kernel_sin and __kernel_cos, for r + t with r in [-pi/4, pi/4] and t tiny.
static inline double near_sin(double r, double t) {
    double z = r * r, v = z * r;
    double p = 8.33333333332248946124e-03 + z * (-1.98412698298579493134e-04 + z * (2.75573137070700676789e-06
        + z * (-2.50507602534068634195e-08 + z * 1.58969099521155010221e-10)));
    return r - ((z * (0.5 * t - v * p) - t) - v * -1.66666666666666324348e-01);
}
static inline double near_cos(double r, double t) {
    double z = r * r, h = 0.5 * z, w = 1.0 - h;
    double p = z * (4.16666666666666019037e-02 + z * (-1.38888888888741095749e-03 + z * (2.48015872894767294178e-05
        + z * (-2.75573143513906633035e-07 + z * (2.08757232129817482790e-09 + z * -1.13596475577881948265e-11)))));
    return w + (((1.0 - w) - h) + (z * p - r * t));
}

#define EIGHTH 0x3FE921FB54442D18ull // pi/4

// Bring x near zero: x = turns * pi/2 + r + t. False if it is too large for this.
// Right angles are common, and once rounded they are very close to the real ones: they must be quick too.
static inline int reduce(double x, double* r, double* t, int64_t* turns) {
    if ((bits(x) & 0x7FFFFFFFFFFFFFFFull) >= 0x4130000000000000ull) return 0; // 2^20, infinities, not a number
    double n = rint(x * 6.36619772367581382433e-01);
    double a = fma(-n, 1.5707963267948966, x); // Exact.
    double w = n * 6.123233995736766e-17, rest = fma(n, 6.123233995736766e-17, -w);
    *turns = (int64_t) n;
    if (__builtin_expect(fabs(a) < 0x1p-32, 0)) {
        // Pi itself, or half of it: what is left is as small as the rest of pi.
        double d = a - w, b = d - a, e = ((a - (d - b)) - (w + b)) - (rest + n * -1.4973849048591698e-33);
        *r = d + e;
        *t = (d - *r) + e;
        return *r != 0;
    }
    *r = a - w;
    *t = ((a - *r) - w) - rest;
    return 1;
}

double __wrap_sin(double x) {
    if ((bits(x) & 0x7FFFFFFFFFFFFFFFull) <= EIGHTH) return near_sin(x, 0);
    double r, t; int64_t n;
    if (__builtin_expect(!reduce(x, &r, &t, &n), 0)) return __real_sin(x);
    double s = near_sin(r, t), c = near_cos(r, t), y = n & 1 ? c : s;
    return real(bits(y) ^ (uint64_t) (n & 2) << 62);
}

double __wrap_cos(double x) {
    if ((bits(x) & 0x7FFFFFFFFFFFFFFFull) <= EIGHTH) return near_cos(x, 0);
    double r, t; int64_t n;
    if (__builtin_expect(!reduce(x, &r, &t, &n), 0)) return __real_cos(x);
    double s = near_sin(r, t), c = near_cos(r, t), y = n & 1 ? s : c;
    return real(bits(y) ^ (uint64_t) ((n + 1) & 2) << 62);
}

// These are exact by definition: the same results, with a division instead of a loop over each bit.
float __wrap_fmodf(float x, float y) {
    uint32_t a = bitsf(x) & 0x7FFFFFFF, b = bitsf(y) & 0x7FFFFFFF, sign = bitsf(x) & 0x80000000;
    if (b >= 0x00800000 && b < 0x7F800000 && a < 0x7F800000) {
        if (a < b) return x;
        uint32_t ea = a >> 23, eb = b >> 23;
        if (ea - eb <= 40) {
            uint64_t m = ((uint64_t) (a & 0x7FFFFF | 0x800000) << (ea - eb)) % (b & 0x7FFFFF | 0x800000);
            return realf(bitsf((float) ((double) m * real((uint64_t) (eb + 1023 - 150) << 52))) | sign);
        }
    }
    return __real_fmodf(x, y);
}

double __wrap_fmod(double x, double y) {
    uint64_t a = bits(x) & 0x7FFFFFFFFFFFFFFFull, b = bits(y) & 0x7FFFFFFFFFFFFFFFull, sign = bits(x) & 0x8000000000000000ull;
    if (b >= 0x0400000000000000ull && b < 0x7FF0000000000000ull && a < 0x7FF0000000000000ull) {
        if (a < b) return x;
        uint64_t left = (a >> 52) - (b >> 52), e = b >> 52;
        if (left <= 55) {
            uint64_t m = a & 0xFFFFFFFFFFFFFull | 0x10000000000000ull, d = b & 0xFFFFFFFFFFFFFull | 0x10000000000000ull;
            for (; left > 11; left -= 11) m = (m << 11) % d;
            m = (m << left) % d;
            return real(bits((double) m * real((e - 52) << 52)) | sign);
        }
    }
    return __real_fmod(x, y);
}
