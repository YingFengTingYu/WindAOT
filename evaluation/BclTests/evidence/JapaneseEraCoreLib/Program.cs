using System;
using System.Globalization;
static void Capture(string title, Func<object> f)
{
    try { Console.WriteLine(title + ":" + f()); }
    catch (ArgumentException ex) { Console.WriteLine(title + ":" + ex.GetType().Name + ":" + ex.ParamName); }
    catch (Exception ex) { Console.WriteLine(title + ":" + ex.GetType().Name); }
}
var j = new JapaneseCalendar();
Capture("era-before-min", () => j.GetEra(new DateTime(1868,10,22)));
Capture("era-at-min", () => j.GetEra(new DateTime(1868,10,23)));
Capture("era-reiwa", () => j.GetEra(new DateTime(2019,5,1)));
Capture("era-heisei", () => j.GetEra(new DateTime(2019,4,30)));
Capture("era-taisho", () => j.GetEra(new DateTime(1912,7,30)));
Capture("eras", () => string.Join(",", j.Eras));
var jl = new JapaneseLunisolarCalendar();
Capture("lunisolar-current-leap", () => jl.GetLeapMonth(29));
Capture("lunisolar-invalid", () => jl.ToFourDigitYear(-1));
Capture("lunisolar-eras", () => string.Join(",", jl.Eras));
Capture("gregorian-leap", () => new GregorianCalendar().GetDaysInYear(2024));
Capture("taiwan-current", () => new TaiwanCalendar().ToDateTime(113,1,1,0,0,0,0).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
