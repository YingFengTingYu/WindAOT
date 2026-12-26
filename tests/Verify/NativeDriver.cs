internal static class NativeDriver
{
    internal const string Text = """
        #include "windaot.h"
        #include "windaot_imports.h"
        #include <cstdio>
        #include <cstring>
        extern "C" float sample_force(int32_t direction, int32_t frame) {
            return float(direction) * float(frame - 100);
        }
        int main() {
            float position = 3.0f;
            float speed = 2.0f;
            int32_t frame = 0;
            if (windaot_Step(&position, &speed, 4, 0.5f, &frame) || position != 5 || speed != 4 || frame != 101) return 1;
            if (windaot_Step(&position, &speed, 2, 1, &frame) || position != 11 || speed != 6 || frame != 102) return 2;
            if (windaot_Step(&position, &speed, 0, -1, &frame) != 1 || frame != 102) return 3;
            if (!windaot_last_error() || std::strcmp(windaot_last_error(), "System.ArgumentOutOfRangeException")) return 4;
            if (windaot_Step(nullptr, &speed, 1, 1, &frame) != 2) return 5;
            if (windaot_Step(&position, &speed, 1, 1, nullptr) != 2) return 6;
            int16_t data[] = {3, -2, 500, -100, 42};
            int32_t total = 0;
            if (windaot_WeightedSum(data, 5, &total) || total != 1309) return 7;
            windaot_reset();
            if (windaot_Step(&position, &speed, 0, 1, &frame) || frame != 101 || position != 17 || windaot_last_error()) return 8;
            windaot_reset();
            if (windaot_Simulate(&position, &speed, -4, 0.5f, &frame) || frame != 101 || speed != 6) return 9;
            if (windaot_Simulate(&position, &speed, -4, 0.5f, &frame) || frame != 102 || speed != 4) return 10;
            windaot_reset();
            std::puts("exports ok");
            return 0;
        }
        """;
}
