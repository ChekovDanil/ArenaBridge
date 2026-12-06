using System;
using System.Linq;
using ArenaBridge;

internal static class CodexSetupMatrix
{
    private static void Main()
    {
        foreach (var server in Catalog.Popular.Where(entry => entry.CodexName != null))
        {
            string added = CodexRegistration.Add(server.CodexName, server.CodexSetup);
            if (!added.StartsWith("Сервер добавлен.", StringComparison.Ordinal))
                throw new InvalidOperationException(server.Title + ": " + added);

            string repeated = CodexRegistration.Add(server.CodexName, server.CodexSetup);
            if (!repeated.StartsWith("В Codex уже есть запись", StringComparison.Ordinal))
                throw new InvalidOperationException(server.Title + ": " + repeated);

            Console.WriteLine("PASS " + server.Title + " registered and detected on the second click");
        }
    }
}
