// Use the game's own simulation checks, with their original clocks,
// embedded data, save round trips and assertions intact. No window or network.
internal static class SimulationWork
{
    internal static long Run(string name, int work)
    {
        var now = new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        long completed = 0;
        for (int i = 0; i < work; i++)
        {
            switch (name)
            {
                case "fields":
                    FieldWorkerTests.Run(now);
                    break;
                case "quests":
                    DailyQuestTests.Run();
                    DailyQuestTests.RunDailyWork();
                    DailyQuestTests.RunSignCalendar();
                    break;
                default:
                    throw new ArgumentException("Unknown workload.");
            }
            completed++;
        }
        return completed;
    }
}
