namespace HeadPhoneTest2
{
    internal static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            // run.bat pide CALIBRATION=1 cuando el turno actual no esta liberado.
            Application.Run(Environment.GetEnvironmentVariable("CALIBRATION") == "1" ? new CalibrationForm() : new Form1());
        }
    }
}