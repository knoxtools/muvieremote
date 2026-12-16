
using System;

namespace MuvieRemote.Agent;

public static class ScreenCaptureTest
{
    public static void Run()
    {
        try
        {
            string filePath = ScreenCapture.CaptureToFile();

            Console.WriteLine();
            Console.WriteLine("MUVIE SCREEN CAPTURE SUCCESSFUL");
            Console.WriteLine($"Screenshot saved to: {filePath}");
            Console.WriteLine();
        }
        catch (Exception ex)
        {
            Console.WriteLine("SCREEN CAPTURE FAILED");
            Console.WriteLine(ex.Message);
        }
    }
}
