namespace CurrencyArbitrage
{
    using System;
    using System.Globalization;
    using System.Numerics;

    internal readonly struct Frac : IEquatable<Frac>, IComparable<Frac>
    {
        public readonly BigInteger N;
        public readonly BigInteger D;

        public static readonly Frac Zero = new(0, 1);
        public static readonly Frac One = new(1, 1);

        public Frac(BigInteger n, BigInteger d)
        {
            if (d.Sign == 0)
            {
                throw new DivideByZeroException();
            }

            if (d.Sign < 0)
            {
                n = -n;
                d = -d;
            }

            var g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(n), d);
            this.N = n / g;
            this.D = d / g;
        }

        public static Frac Of(long n) => new(n, 1);

        public int Sign => this.N.Sign;

        public bool IsPositive => this.N.Sign > 0;

        public Frac Reciprocal() => new(this.D, this.N);

        public static Frac operator +(Frac a, Frac b) => new(a.N * b.D + b.N * a.D, a.D * b.D);

        public static Frac operator -(Frac a, Frac b) => new(a.N * b.D - b.N * a.D, a.D * b.D);

        public static Frac operator *(Frac a, Frac b) => new(a.N * b.N, a.D * b.D);

        public static Frac operator /(Frac a, Frac b) => new(a.N * b.D, a.D * b.N);

        public int CompareTo(Frac other) => (this.N * other.D).CompareTo(other.N * this.D);

        public bool Equals(Frac other) => this.N.Equals(other.N) && this.D.Equals(other.D);

        public override bool Equals(object? obj) => obj is Frac other && this.Equals(other);

        public override int GetHashCode() => HashCode.Combine(this.N, this.D);

        public static bool operator ==(Frac a, Frac b) => a.Equals(b);

        public static bool operator !=(Frac a, Frac b) => !a.Equals(b);

        public long Floor() => (long)(this.N / this.D);

        public long Ceil()
        {
            var q = BigInteger.DivRem(this.N, this.D, out var r);
            if (r.Sign > 0)
            {
                q += 1;
            }

            return (long)q;
        }

        public double ToDouble() => (double)this.N / (double)this.D;

        public string RatString() => this.D.IsOne ? this.N.ToString() : $"{this.N}/{this.D}";

        public string FloatTrim(int decimals)
        {
            var text = this.ToDouble().ToString("F" + decimals, CultureInfo.InvariantCulture);
            return text.TrimEnd('0').TrimEnd('.');
        }

        public static Frac FromDouble(double value, int decimals = 6)
        {
            var scale = (long)Math.Pow(10, decimals);
            return new Frac((long)Math.Round(value * scale, MidpointRounding.AwayFromZero), scale);
        }

        public static bool TryParseDecimal(string value, out Frac frac)
        {
            frac = default;
            value = value.Trim();
            if (value.Length == 0)
            {
                return false;
            }

            var parts = value.Split('.');
            if (parts.Length > 2)
            {
                return false;
            }

            var integer = parts[0];
            var fraction = parts.Length == 2 ? parts[1] : string.Empty;
            if (integer.Length == 0 || (parts.Length == 2 && fraction.Length == 0))
            {
                return false;
            }

            foreach (var ch in integer + fraction)
            {
                if (ch is < '0' or > '9')
                {
                    return false;
                }
            }

            if (!BigInteger.TryParse(integer + fraction, out var n) || n.Sign <= 0)
            {
                return false;
            }

            BigInteger d = 1;
            for (var i = 0; i < fraction.Length; i++)
            {
                d *= 10;
            }

            frac = new Frac(n, d);
            return true;
        }

        public static bool TryParseRatio(string value, out Frac left, out Frac right)
        {
            left = default;
            right = default;
            value = value.Trim();
            if (value.IndexOfAny(['<', '>']) >= 0)
            {
                return false;
            }

            var parts = value.Split(':');
            return parts.Length == 2
                && TryParseDecimal(parts[0], out left)
                && TryParseDecimal(parts[1], out right);
        }

        public static bool TryParseInventory(string value, out long stock)
        {
            stock = 0;
            value = value.Trim().Replace(",", string.Empty).Replace("，", string.Empty);
            if (value.Length == 0)
            {
                return false;
            }

            foreach (var ch in value)
            {
                if (ch is < '0' or > '9')
                {
                    return false;
                }
            }

            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out stock) && stock > 0;
        }
    }
}
