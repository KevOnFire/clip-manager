namespace ClipManager.Core.Guide;

/// <summary>
/// Ein Wert, der weich zu seinem Ziel gleitet, ohne darüber hinauszuschießen. Ändert sich das Ziel unterwegs, geht es ohne Ruck dorthin weiter:
/// Anders als bei einer Animation mit fester Dauer bleibt die Geschwindigkeit erhalten.
/// </summary>
public sealed class Spring
{
    private const double Close = 0.05;

    private double _target, _velocity, _speed = 10;

    public double Value { get; private set; }

    /// <param name="speed">Größer = schneller. Nach etwa 6,5 / speed Sekunden ist es praktisch da.</param>
    public void To(double target, double speed) => (_target, _speed) = (target, speed);

    /// <summary>Sofort ans Ziel.</summary>
    public void Jump() => (Value, _velocity) = (_target, 0);

    /// <summary>Ein Stück weiter. False = angekommen.</summary>
    public bool Step(double seconds)
    {
        // Gedämpfte Feder, genau gerechnet: Das Ergebnis hängt nicht davon ab, wie viele Bilder pro Sekunde der PC schafft
        var away = Value - _target;
        var push = _velocity + _speed * away;
        var fade = Math.Exp(-_speed * seconds);
        Value = _target + (away + push * seconds) * fade;
        _velocity = (_velocity - _speed * push * seconds) * fade;
        if (Math.Abs(Value - _target) < Close && Math.Abs(_velocity) < 1)
        {
            Jump();
            return false;
        }

        return true;
    }
}
