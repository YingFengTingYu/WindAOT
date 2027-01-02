using System.Globalization;
static class Program {
    static void Check(Calendar calendar) {
        var date = new DateTime(2020, 1, 25);
        int y=calendar.GetYear(date),m=calendar.GetMonth(date),d=calendar.GetDayOfMonth(date);
        var result=new DateOnly(y,m,d,calendar);
        Console.WriteLine(calendar.GetType().Name+":"+result.DayNumber+":"+result.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
    }
    static void Failure(int y,int m,int d,Calendar? calendar) {
        try { Console.WriteLine(new DateOnly(y,m,d,calendar!).DayNumber); }
        catch(ArgumentException e) { Console.WriteLine(e.GetType().Name+":"+e.ParamName); }
    }
    static void Main() {
        Check(new GregorianCalendar()); Check(new ChineseLunisolarCalendar()); Check(new HebrewCalendar()); Check(new HijriCalendar());
        Failure(2020,1,1,null); Failure(2020,13,1,new GregorianCalendar());
        Console.WriteLine(new DateOnly(2020,1,25).DayNumber);
    }
}
