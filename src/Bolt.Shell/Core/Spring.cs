namespace Bolt.Shell.Core;

/// <summary>
/// Damped spring, same model as the design draft.
/// response = period of the undamped oscillation (s), damping = ratio (1 = critical).
/// </summary>
public sealed class Spring
{
    public double Value;
    public double Target;
    public double Velocity;

    public Spring(double v) { Value = v; Target = v; }

    public void Step(double dt, double response, double damping)
    {
        double k = Math.Pow(2 * Math.PI / response, 2);
        double c = 4 * Math.PI * damping / response;
        Velocity += (-k * (Value - Target) - c * Velocity) * dt;
        Value += Velocity * dt;
    }

    public bool AtRest(double eps = 0.02) => Math.Abs(Value - Target) < eps && Math.Abs(Velocity) < eps * 10;

    public void Snap() { Value = Target; Velocity = 0; }
}

public readonly record struct MotionParams(double Response, double Damping, double Stretch)
{
    public static MotionParams For(MotionPreset p) => p switch
    {
        MotionPreset.OnePlus => new(0.40, 0.68, 1.0),
        MotionPreset.Xiaomi => new(0.28, 0.92, 0.35),
        _ => new(0.34, 0.82, 0.0),
    };
}
