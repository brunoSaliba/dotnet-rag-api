// Uso: RagApi.FakePdfWorker.dll <modo> <arquivo-de-pid> [argumentos do protocolo...]
// Cada modo simula uma falha do worker real; o teste lê o PID para provar que o processo foi morto.
using System.Globalization;
using System.Text;

var mode = args[0];

// O probe do startup também usa este comando: o PID só é escrito por um worker de upload.
if (args.Contains("--probe"))
{
    return 0;
}

// Escrita atômica: o teste nunca lê um PID pela metade.
var temporary = args[1] + ".tmp";
File.WriteAllText(temporary, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
File.Move(temporary, args[1]);

using var stdin = Console.OpenStandardInput();
using var stdout = Console.OpenStandardOutput();
using var stderr = Console.OpenStandardError();

switch (mode)
{
    case "crash":
        return 134;

    case "hang":
        Thread.Sleep(Timeout.Infinite);
        return 0;

    case "flood-stdout":
        var chunk = Encoding.ASCII.GetBytes(new string('a', 64 * 1024));
        while (true)
        {
            stdout.Write(chunk);
        }

    case "flood-stderr":
        // Vários MB sem quebra de linha antes da resposta válida: o pai precisa drenar o stderr sem guardá-lo.
        stdin.CopyTo(Stream.Null);
        var noise = Encoding.ASCII.GetBytes(new string('e', 64 * 1024));
        for (var i = 0; i < 128; i++)
        {
            stderr.Write(noise);
        }

        stdout.Write("""{"kind":"pages","pages":[{"number":1,"text":"texto do worker falso"}]}"""u8);
        return 0;

    case "garbage":
        stdout.Write("isto não é JSON"u8);
        return 0;

    case "forged-reason":
        // Motivo que só a API pode decidir: o pai não deve aceitar.
        stdout.Write("""{"kind":"rejected","reason":"NoExtractableText"}"""u8);
        return 3;

    case "alloc":
        // Aloca até 1 GB. Com o limite de heap efetivo, morre de OOM antes; sem ele, devolve sucesso e o teste falha.
        var blocks = new List<byte[]>();
        for (var i = 0; i < 1024; i++)
        {
            var block = new byte[1024 * 1024];
            Array.Fill(block, (byte)1);
            blocks.Add(block);
        }

        GC.KeepAlive(blocks);
        stdout.Write("""{"kind":"pages","pages":[{"number":1,"text":"limite de heap ignorado"}]}"""u8);
        return 0;

    default:
        return 2;
}
