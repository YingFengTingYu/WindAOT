using System.Globalization;
Calendar[] calendars={new GregorianCalendar(),new JapaneseCalendar(),new TaiwanCalendar(),new KoreanCalendar(),new ThaiBuddhistCalendar(),new HijriCalendar(),new PersianCalendar(),new HebrewCalendar(),new ChineseLunisolarCalendar()};
foreach (Calendar calendar in calendars) {
 Console.WriteLine(calendar.GetType().Name+":"+calendar.TwoDigitYearMax);
}
