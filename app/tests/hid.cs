using System;
using Perifericious;

// Smoke test for Hid.cs: lists the collections of the three target devices.
static class HidTest
{
    static void Main()
    {
        foreach (var f in new[] { "vid_1b1c", "vid_046d&pid_c53f", "vid_048d&pid_c988" })
            foreach (var i in Hid.Find(f))
                Console.WriteLine("{0,-18} {1}", f, i);
    }
}
