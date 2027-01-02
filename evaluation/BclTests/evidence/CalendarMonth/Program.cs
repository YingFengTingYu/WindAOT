using System.Globalization;
static class Program {
    static void Check(Calendar calendar) {
        var date=new DateTime(2020,1,25); int y=calendar.GetYear(date);
        foreach(int month in new[]{-1,0,14}) {
            try { Console.WriteLine(calendar.GetDaysInMonth(y,month)); }
            catch(ArgumentOutOfRangeException e) { Console.WriteLine(calendar.GetType().Name+":"+e.ParamName+":"+e.ActualValue+":"+e.Message); }
        }
    }
    static void Main() {Check(new HijriCalendar());Check(new UmAlQuraCalendar());Check(new ChineseLunisolarCalendar());Check(new PersianCalendar());}
}
