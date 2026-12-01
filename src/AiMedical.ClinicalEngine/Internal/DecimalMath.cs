namespace AiMedical.ClinicalEngine.Internal;

internal static class DecimalMath
{
    private const decimal Ln2 = 0.6931471805599453094172321215m;
    private const decimal SqrtTwoPi = 2.5066282746310005024157652848m;
    private const decimal SeriesEpsilon = 0.00000000000000000000000001m;

    public static decimal Round(decimal value, int decimals = 2) =>
        decimal.Round(value, decimals, MidpointRounding.AwayFromZero);

    public static decimal Sqrt(decimal value)
    {
        if (value < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Square root requires a non-negative input.");
        }

        if (value == 0m)
        {
            return 0m;
        }

        decimal scaled = value;
        decimal scale = 1m;
        while (scaled >= 100m)
        {
            scaled /= 100m;
            scale *= 10m;
        }

        while (scaled < 1m)
        {
            scaled *= 100m;
            scale /= 10m;
        }

        decimal estimate = ((scaled + 1m) * 0.5m) * scale;
        for (int iteration = 0; iteration < 32; iteration++)
        {
            decimal next = (estimate + (value / estimate)) * 0.5m;
            if (next == estimate || decimal.Abs(next - estimate) <= SeriesEpsilon * next)
            {
                return next;
            }

            estimate = next;
        }

        return estimate;
    }

    public static decimal Ln(decimal value)
    {
        if (value <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Natural logarithm requires a strictly positive input.");
        }

        if (value == 1m)
        {
            return 0m;
        }

        decimal mantissa = value;
        int exponentTwo = 0;
        while (mantissa >= 1.5m)
        {
            mantissa *= 0.5m;
            exponentTwo++;
        }

        while (mantissa < 0.75m)
        {
            mantissa *= 2m;
            exponentTwo--;
        }

        decimal ratio = (mantissa - 1m) / (mantissa + 1m);
        decimal ratioSquared = ratio * ratio;
        decimal power = ratio;
        decimal sum = ratio;

        for (int termIndex = 1; termIndex <= 28; termIndex++)
        {
            power *= ratioSquared;
            decimal term = power / ((2 * termIndex) + 1);
            sum += term;
            if (decimal.Abs(term) <= SeriesEpsilon)
            {
                break;
            }
        }

        return (exponentTwo * Ln2) + (2m * sum);
    }

    public static decimal Exp(decimal value)
    {
        if (value == 0m)
        {
            return 1m;
        }

        if (value > 64m)
        {
            throw new OverflowException("Exponential argument exceeds decimal range.");
        }

        if (value < -64m)
        {
            return 0m;
        }

        int powerOfTwo = (int)decimal.Round(value / Ln2, 0, MidpointRounding.AwayFromZero);
        decimal remainder = value - (powerOfTwo * Ln2);

        decimal sum = 1m;
        decimal term = 1m;
        for (int index = 1; index <= 28; index++)
        {
            term = (term * remainder) / index;
            sum += term;
            if (decimal.Abs(term) <= SeriesEpsilon)
            {
                break;
            }
        }

        return ScaleByPowerOfTwo(sum, powerOfTwo);
    }

    public static decimal Pow(decimal baseValue, decimal exponent)
    {
        if (exponent == 0m || baseValue == 1m)
        {
            return 1m;
        }

        if (baseValue == 0m)
        {
            if (exponent > 0m)
            {
                return 0m;
            }

            throw new ArgumentOutOfRangeException(nameof(exponent), exponent, "Zero cannot be raised to a non-positive power.");
        }

        if (decimal.IsInteger(exponent) && exponent is >= -128m and <= 128m)
        {
            return PowInt(baseValue, (int)exponent);
        }

        if (baseValue < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(baseValue), baseValue, "Negative base cannot be raised to a fractional exponent.");
        }

        return Exp(exponent * Ln(baseValue));
    }

    public static decimal PowInt(decimal baseValue, int exponent)
    {
        if (exponent == 0)
        {
            return 1m;
        }

        bool invert = exponent < 0;
        long absExponent = Math.Abs((long)exponent);
        decimal result = 1m;
        decimal factor = baseValue;

        while (absExponent > 0)
        {
            if ((absExponent & 1L) == 1L)
            {
                result *= factor;
            }

            absExponent >>= 1;
            if (absExponent > 0)
            {
                factor *= factor;
            }
        }

        return invert ? 1m / result : result;
    }

    public static decimal StandardNormalCdf(decimal zScore)
    {
        if (zScore <= -8.5m)
        {
            return 0m;
        }

        if (zScore >= 8.5m)
        {
            return 1m;
        }

        if (zScore == 0m)
        {
            return 0.5m;
        }

        decimal absZ = decimal.Abs(zScore);
        decimal t = 1m / (1m + (0.2316419m * absZ));
        decimal pdf = Exp(-(absZ * absZ) * 0.5m) / SqrtTwoPi;
        decimal polynomial = t * (0.319381530m
            + (t * (-0.356563782m
            + (t * (1.781477937m
            + (t * (-1.821255978m
            + (t * 1.330274429m))))))));

        decimal upperTail = pdf * polynomial;
        decimal cdf = zScore >= 0m ? 1m - upperTail : upperTail;
        return decimal.Clamp(cdf, 0m, 1m);
    }

    private static decimal ScaleByPowerOfTwo(decimal value, int powerOfTwo)
    {
        decimal result = value;
        if (powerOfTwo > 0)
        {
            for (int i = 0; i < powerOfTwo; i++)
            {
                result *= 2m;
            }

            return result;
        }

        for (int i = 0; i < -powerOfTwo; i++)
        {
            result *= 0.5m;
        }

        return result;
    }
}
