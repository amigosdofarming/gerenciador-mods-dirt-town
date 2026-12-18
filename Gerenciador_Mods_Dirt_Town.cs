// Gerenciador de Mods do Dirt Town - Amigos do Farming
// Versao 1.2 (teste), 18/12/2026: o pacote para o amigo leva e instala o Dirt Town Mod Loader (licenca MIT).
//
// O que faz: lista os mods instalados, desinstala (move para o backup), restaura,
// liga/desliga e instala zips arrastados para a janela.
// Regras de seguranca:
//   - nunca apaga um mod: o que sai vai para AppData\Roaming\Dirt Town\backup_mods\<data e hora>;
//   - mostra antes o que vai mudar e so faz depois do "Fazer agora";
//   - se algo falhar no meio, desfaz o que ja tinha feito;
//   - nao mexe no save, no version.dll (Mod Loader) nem no adf_cambio_geral (protegido);
//   - com o jogo aberto, nao muda nada.
// Montado com o csc.exe do proprio Windows (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AdF.Gerenciador
{
    // =====================================================================================
    // Leitura simples do mod.toml (so o que o gerenciador precisa)
    // =====================================================================================
    public class ModToml
    {
        public Dictionary<string, string> Chaves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Itens = new List<string>();
        public List<string> Jogos = new List<string>();
        public string SemVer;

        public string Pega(string chave)
        {
            string v;
            return Chaves.TryGetValue(chave, out v) ? v : null;
        }

        public static ModToml Ler(string arquivo)
        {
            return LerTexto(File.ReadAllText(arquivo, Encoding.UTF8));
        }

        public static ModToml LerTexto(string texto)
        {
            ModToml m = new ModToml();
            string tabela = null;
            foreach (string bruta in texto.Replace("\r", "").Split('\n'))
            {
                string t = bruta.Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("#"))
                {
                    Match s = Regex.Match(t, @"^#\s*SemVer\s*=\s*(\S+)", RegexOptions.IgnoreCase);
                    if (s.Success && m.SemVer == null) m.SemVer = s.Groups[1].Value;
                    continue;
                }
                if (t.StartsWith("["))
                {
                    tabela = t.Trim('[', ']', ' ', '\t').ToLowerInvariant();
                    continue;
                }
                int igual = t.IndexOf('=');
                if (igual <= 0) continue;
                string chave = t.Substring(0, igual).Trim().Trim('"', '\'');
                string resto = TirarComentario(t.Substring(igual + 1).Trim());
                if (tabela == null)
                {
                    if (chave.Equals("game", StringComparison.OrdinalIgnoreCase) && resto.StartsWith("["))
                    {
                        foreach (Match a in Regex.Matches(resto, "\"([^\"]*)\"|'([^']*)'"))
                            m.Jogos.Add(a.Groups[1].Success && a.Groups[1].Length > 0 ? a.Groups[1].Value : a.Groups[2].Value);
                    }
                    m.Chaves[chave] = Valor(resto);
                }
                else if (tabela == "item" && chave.Equals("id", StringComparison.OrdinalIgnoreCase))
                {
                    m.Itens.Add(Valor(resto));
                }
            }
            return m;
        }

        static string TirarComentario(string v)
        {
            char aspa = '\0';
            for (int i = 0; i < v.Length; i++)
            {
                char c = v[i];
                if (aspa != '\0')
                {
                    if (aspa == '"' && c == '\\') { i++; continue; }
                    if (c == aspa) aspa = '\0';
                }
                else if (c == '"' || c == '\'') aspa = c;
                else if (c == '#') return v.Substring(0, i).Trim();
            }
            return v.Trim();
        }

        static string Valor(string v)
        {
            if (v.StartsWith("\""))
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 1; i < v.Length; i++)
                {
                    char c = v[i];
                    if (c == '"') break;
                    if (c == '\\' && i + 1 < v.Length)
                    {
                        char e = v[++i];
                        if (e == 'n') sb.Append('\n');
                        else if (e == 't') sb.Append('\t');
                        else if (e == 'u' && i + 4 < v.Length)
                        {
                            int cod;
                            if (int.TryParse(v.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cod))
                            { sb.Append((char)cod); i += 4; }
                        }
                        else sb.Append(e);
                        continue;
                    }
                    sb.Append(c);
                }
                return sb.ToString();
            }
            if (v.StartsWith("'"))
            {
                int fim = v.IndexOf('\'', 1);
                return fim > 0 ? v.Substring(1, fim - 1) : v.Substring(1);
            }
            return v;
        }
    }

    // =====================================================================================
    // Uma pasta de mod no disco
    // =====================================================================================
    public enum Local { Jogo, Perfil, Oficina }

    public class Parte
    {
        public Local Onde;
        public string Pasta;          // caminho completo como esta no disco
        public string NomePasta;      // nome da pasta como esta no disco (pode ter "_" na frente)
        public string NomeBase;       // nome sem o "_"
        public bool Oficial;          // format = 2
        public string Id, Nome, Autor, Versao, Foto, OrigemModLoader, Descricao;
        public List<string> Itens = new List<string>();
        public List<string> Jogos = new List<string>();
        public bool DesligadoPasta;   // Mod Loader: "_" na frente da pasta
        public bool DesligadoToml;    // Mod Loader: enabled = false
        public bool DesligadoJogo;    // oficial/Oficina: [[mod_off]] no settings.machine.toml

        public bool Ligado { get { return !DesligadoPasta && !DesligadoToml && !DesligadoJogo; } }

        public string Rotulo
        {
            get
            {
                if (Onde == Local.Oficina) return "oficina\\" + NomePasta;
                return (Onde == Local.Jogo ? "jogo\\" : "perfil\\") + NomePasta;
            }
        }
        public string Tipo
        {
            get { return Onde == Local.Oficina ? "Oficina" : Oficial ? "Oficial" : "Mod Loader"; }
        }
    }

    public class Grupo
    {
        public List<Parte> Partes = new List<Parte>();
        public string Nome, Autor, Versao, Foto;
        public bool Protegido;
        public bool ForaDaVersao;
        public string MP;          // auto, steam, ok, naotestado, single
        public bool MPMarcadoAMao;
        public string Link;
        public bool DoUsuario;     // feito pelo Amigos do Farming
        public bool TemModLoader { get { return Partes.Any(p => p.Onde == Local.Jogo); } }
        public string Chave { get { return Partes[0].NomeBase; } }
        public bool Oficina { get { return Partes.Count > 0 && Partes[0].Onde == Local.Oficina; } }
        public bool TodosLigados { get { return Partes.All(p => p.Ligado); } }
        public bool NenhumLigado { get { return Partes.All(p => !p.Ligado); } }
        public string Tipos
        {
            get
            {
                List<string> t = new List<string>();
                foreach (Parte p in Partes) if (!t.Contains(p.Tipo)) t.Add(p.Tipo);
                t.Sort((a, b) => b.CompareTo(a)); // "Oficial" antes de "Mod Loader"
                return string.Join(" + ", t.ToArray());
            }
        }
    }

    public class ParteBackup
    {
        public bool Arquivo;     // version.dll guardado em jogo_raiz
        public Local Onde;
        public string Pasta, NomePasta, Nome, Foto, Versao;
    }

    public class EntradaBackup
    {
        public string Pasta, Carimbo, Nome, Motivo, Data;
        public List<ParteBackup> Partes = new List<ParteBackup>();
        public string Foto { get { foreach (ParteBackup p in Partes) if (p.Foto != null) return p.Foto; return null; } }
    }

    // =====================================================================================
    // Plano: lista do que vai mudar, que o usuario confere antes
    // =====================================================================================
    public abstract class Acao
    {
        public abstract void Fazer(Execucao ex);
        public abstract void Desfazer(Execucao ex);
    }

    public class Linha
    {
        public string Texto;
        public bool Marcada = true;
        public List<Acao> Acoes = new List<Acao>();
    }

    public class Plano
    {
        public string Titulo, Explicacao, BotaoOk = "Fazer agora";
        public List<Linha> Linhas = new List<Linha>();
        public List<Acao> Finais = new List<Acao>();
        public List<string> Avisos = new List<string>();
        public Action Limpeza;
    }

    public class Execucao
    {
        public Nucleo N;
        public string CopiaSettings;
        public List<string> Feito = new List<string>();
        public List<string> Problemas = new List<string>();
    }

    public class NotaBackup : Acao
    {
        public string Pasta, Motivo, Nome;
        public List<string> Partes = new List<string>();   // "jogo|pasta|caminho original"
        public override void Fazer(Execucao ex)
        {
            if (Partes.Count == 0) return;
            string arq = Path.Combine(Pasta, "gerenciador.txt");
            StringBuilder sb = new StringBuilder();
            if (!File.Exists(arq))
            {
                sb.AppendLine("# Gerenciador de Mods do Dirt Town - Amigos do Farming");
                sb.AppendLine("# Estas pastas saíram da instalação. Para devolver, use RESTAURAR no gerenciador.");
                sb.AppendLine("motivo=" + Motivo);
                sb.AppendLine("nome=" + Nome);
                sb.AppendLine("data=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            foreach (string p in Partes) sb.AppendLine("parte=" + p);
            File.AppendAllText(arq, sb.ToString(), new UTF8Encoding(false));
        }
        public override void Desfazer(Execucao ex) { }
    }

    public class AcaoMover : Acao
    {
        public string Origem, Destino, Rotulo;
        public NotaBackup Nota;   // quando o destino e o backup
        public override void Fazer(Execucao ex)
        {
            if (!Directory.Exists(Origem)) throw new IOException("Não achei a pasta: " + Origem);
            if (Directory.Exists(Destino) || File.Exists(Destino)) throw new IOException("Já existe: " + Destino);
            Directory.CreateDirectory(Path.GetDirectoryName(Destino));
            Nucleo.MoverPasta(Origem, Destino);
            if (Nota != null) Nota.Partes.Add(Rotulo + "|" + Origem);
            ex.Feito.Add("movida: " + Origem + "  ->  " + Destino);
        }
        public override void Desfazer(Execucao ex)
        {
            if (Directory.Exists(Destino) && !Directory.Exists(Origem))
            {
                Nucleo.MoverPasta(Destino, Origem);
                if (Nota != null) Nota.Partes.Remove(Rotulo + "|" + Origem);
                ex.Feito.Add("desfeito: " + Destino + "  ->  " + Origem);
            }
        }
    }

    public class AcaoCopiar : Acao
    {
        public string Origem, Destino, Registro;
        public List<string> Registrar;
        public override void Fazer(Execucao ex)
        {
            if (Directory.Exists(Destino) || File.Exists(Destino)) throw new IOException("Já existe: " + Destino);
            Directory.CreateDirectory(Path.GetDirectoryName(Destino));
            try { Nucleo.CopiarPasta(Origem, Destino); }
            catch { try { if (Directory.Exists(Destino)) Directory.Delete(Destino, true); } catch { } throw; }
            if (Registrar != null) Registrar.Add(Registro);
            ex.Feito.Add("instalada: " + Destino);
        }
        public override void Desfazer(Execucao ex)
        {
            // apaga so a copia que esta mesma acao acabou de criar
            if (Directory.Exists(Destino)) Directory.Delete(Destino, true);
            if (Registrar != null) Registrar.Remove(Registro);
            ex.Feito.Add("desfeito: cópia de " + Destino + " retirada");
        }
    }

    public class AcaoMoverArquivo : Acao
    {
        public string Origem, Destino, Rotulo;
        public NotaBackup Nota;
        public override void Fazer(Execucao ex)
        {
            if (!File.Exists(Origem)) throw new IOException("Não achei o arquivo: " + Origem);
            if (File.Exists(Destino) || Directory.Exists(Destino)) throw new IOException("Já existe: " + Destino);
            Directory.CreateDirectory(Path.GetDirectoryName(Destino));
            File.Move(Origem, Destino);
            if (Nota != null) Nota.Partes.Add(Rotulo + "|" + Origem);
            ex.Feito.Add("movido: " + Origem + "  ->  " + Destino);
        }
        public override void Desfazer(Execucao ex)
        {
            if (File.Exists(Destino) && !File.Exists(Origem))
            {
                File.Move(Destino, Origem);
                if (Nota != null) Nota.Partes.Remove(Rotulo + "|" + Origem);
                ex.Feito.Add("desfeito: " + Destino + "  ->  " + Origem);
            }
        }
    }

    public class AcaoCopiarArquivo : Acao
    {
        public string Origem, Destino;
        public override void Fazer(Execucao ex)
        {
            if (File.Exists(Destino)) throw new IOException("Já existe: " + Destino);
            Directory.CreateDirectory(Path.GetDirectoryName(Destino));
            File.Copy(Origem, Destino);
            ex.Feito.Add("instalado: " + Destino);
        }
        public override void Desfazer(Execucao ex)
        {
            // apaga so a copia que esta mesma acao acabou de criar
            if (File.Exists(Destino)) File.Delete(Destino);
            ex.Feito.Add("desfeito: cópia de " + Destino + " retirada");
        }
    }

    public class AcaoModOff : Acao
    {
        public string Id;
        public bool Desligar;
        public override void Fazer(Execucao ex)
        {
            ex.N.GuardarCopiaSettings(ex);
            ex.N.EditarModOff(Id, Desligar);
            ex.Feito.Add((Desligar ? "desligado no jogo: " : "ligado no jogo: ") + Id);
        }
        public override void Desfazer(Execucao ex)
        {
            ex.N.EditarModOff(Id, !Desligar);
            ex.Feito.Add("desfeito: mod_off de " + Id);
        }
    }

    public class AcaoRegistrarInstalacao : Acao
    {
        public string Pacote;
        public List<string> Partes = new List<string>();
        public override void Fazer(Execucao ex)
        {
            if (Partes.Count == 0) return;
            Directory.CreateDirectory(ex.N.Dados);
            File.AppendAllText(Path.Combine(ex.N.Dados, "instalacoes.txt"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + Pacote + "\t" + string.Join(";", Partes.ToArray()) + Environment.NewLine,
                new UTF8Encoding(false));
        }
        public override void Desfazer(Execucao ex) { }
    }

    public class AcaoArrumarBackup : Acao
    {
        public string Pasta;
        public override void Fazer(Execucao ex)
        {
            if (!Directory.Exists(Pasta)) return;
            List<string> restantes = new List<string>();
            foreach (string lado in new string[] { "jogo", "perfil" })
            {
                string d = Path.Combine(Pasta, lado);
                if (!Directory.Exists(d)) continue;
                foreach (string sub in Directory.GetDirectories(d)) restantes.Add(lado + "\\" + Path.GetFileName(sub));
                if (Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d);
            }
            string raizJogo = Path.Combine(Pasta, "jogo_raiz");
            if (Directory.Exists(raizJogo))
            {
                foreach (string f in Directory.GetFiles(raizJogo)) restantes.Add("jogo_raiz\\" + Path.GetFileName(f));
                if (Directory.GetFileSystemEntries(raizJogo).Length == 0) Directory.Delete(raizJogo);
            }
            string nota = Path.Combine(Pasta, "gerenciador.txt");
            if (restantes.Count == 0)
            {
                // so sobrou a anotacao do proprio gerenciador: a pasta de backup vazia sai
                if (File.Exists(nota)) File.Delete(nota);
                if (Directory.GetFileSystemEntries(Pasta).Length == 0) Directory.Delete(Pasta);
                ex.Feito.Add("backup esvaziado e retirado: " + Pasta);
            }
            else if (File.Exists(nota))
            {
                List<string> linhas = new List<string>();
                foreach (string l in File.ReadAllLines(nota, Encoding.UTF8))
                {
                    if (l.StartsWith("parte="))
                    {
                        string[] c = l.Substring(6).Split('|');
                        if (c.Length >= 2 && !restantes.Contains(c[0] + "\\" + c[1])) continue;
                    }
                    linhas.Add(l);
                }
                File.WriteAllLines(nota, linhas.ToArray(), new UTF8Encoding(false));
            }
        }
        public override void Desfazer(Execucao ex) { }
    }

    public class AcaoModoMP : Acao
    {
        public bool Entrar;
        public List<string> Partes = new List<string>();   // Local|NomeBase|Id
        public override void Fazer(Execucao ex)
        {
            Nucleo n = ex.N;
            List<Parte> agora = n.LerPartes();
            Func<string, Parte> achar = a =>
            {
                string[] c = a.Split('|');
                return agora.FirstOrDefault(x => c.Length >= 2 && x.Onde.ToString() == c[0] && x.NomeBase.Equals(c[1], StringComparison.OrdinalIgnoreCase));
            };
            List<string> guardar = new List<string>();
            if (Entrar)
            {
                if (File.Exists(n.ArquivoModoMP))
                    guardar.AddRange(File.ReadAllLines(n.ArquivoModoMP, Encoding.UTF8).Where(x => !x.StartsWith("#") && x.Trim() != ""));
                foreach (string a in Partes) { Parte p = achar(a); if (p != null && !p.Ligado && !guardar.Contains(a)) guardar.Add(a); }
            }
            else if (File.Exists(n.ArquivoModoMP))
            {
                foreach (string a in File.ReadAllLines(n.ArquivoModoMP, Encoding.UTF8).Where(x => !x.StartsWith("#") && x.Trim() != ""))
                { Parte p = achar(a); if (p != null && !p.Ligado) guardar.Add(a); }
            }
            if (guardar.Count == 0)
            {
                if (File.Exists(n.ArquivoModoMP)) File.Delete(n.ArquivoModoMP);
                ex.Feito.Add("modo multiplayer: desligado");
            }
            else
            {
                Directory.CreateDirectory(n.Dados);
                List<string> l = new List<string>();
                l.Add("# Modo multiplayer ligado em " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ". Mods desligados por ele:");
                l.AddRange(guardar);
                File.WriteAllLines(n.ArquivoModoMP, l.ToArray(), new UTF8Encoding(false));
                ex.Feito.Add("modo multiplayer: " + guardar.Count + " parte(s) desligada(s)");
            }
        }
        public override void Desfazer(Execucao ex) { }
    }

    // =====================================================================================
    // Nucleo: pastas, leitura dos mods, planos e execucao
    // =====================================================================================
    public class Nucleo
    {
        public string PastaJogo, ModsJogo, Raiz, Perfil, ModsPerfil, OficinaPerfil, Backups, Dados, Settings;
        public string VersaoLoader, VersaoJogo, BuildJogo;
        public bool LoaderInstalado;
        public HashSet<string> Protegidos = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "adf_cambio_geral" };
        public HashSet<string> Destravados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool? JogoAbertoTeste;   // so para os testes
        public string Erro;

        // ------------------------------------------------------------------ pastas
        public static Nucleo Abrir(string[] args)
        {
            Nucleo n = new Nucleo();
            string jogo = Arg(args, "--jogo"), raiz = Arg(args, "--raiz"), perfil = Arg(args, "--perfil");
            n.PastaJogo = jogo ?? AcharJogo();
            n.Raiz = raiz ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dirt Town");
            n.Perfil = perfil ?? AcharPerfil(n.Raiz);
            if (n.PastaJogo == null) n.Erro = "Não achei a pasta do Dirt Town (dirttown.exe).";
            else if (n.Perfil == null) n.Erro = "Não achei o perfil do jogo em " + n.Raiz + ". Abra o jogo uma vez antes.";
            if (n.PastaJogo != null) n.ModsJogo = Path.Combine(n.PastaJogo, "mods");
            if (n.Perfil != null)
            {
                n.ModsPerfil = Path.Combine(n.Perfil, "mods");
                n.OficinaPerfil = Path.Combine(n.Perfil, "workshop-mods");
                n.Settings = Path.Combine(n.Perfil, "settings.machine.toml");
            }
            n.Backups = Path.Combine(n.Raiz, "backup_mods");
            n.Dados = Path.Combine(n.Raiz, "gerenciador_mods");
            n.LerVersoes();
            return n;
        }

        static string Arg(string[] args, string nome)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == nome) return args[i + 1];
            return null;
        }

        static string AcharJogo()
        {
            List<string> c = new List<string>();
            c.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Dirt Town");
            try
            {
                string steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (!string.IsNullOrEmpty(steam))
                {
                    steam = steam.Replace('/', '\\');
                    c.Add(Path.Combine(steam, @"steamapps\common\Dirt Town"));
                    string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdf))
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                            c.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), @"steamapps\common\Dirt Town"));
                }
            }
            catch { }
            foreach (string p in c) if (File.Exists(Path.Combine(p, "dirttown.exe"))) return p;
            return null;
        }

        static string AcharPerfil(string raiz)
        {
            if (!Directory.Exists(raiz)) return null;
            DirectoryInfo melhor = null;
            foreach (DirectoryInfo d in new DirectoryInfo(raiz).GetDirectories())
            {
                if (!Regex.IsMatch(d.Name, @"^\d+$") || !Directory.Exists(Path.Combine(d.FullName, "saves"))) continue;
                if (melhor == null || d.LastWriteTime > melhor.LastWriteTime) melhor = d;
            }
            return melhor == null ? null : melhor.FullName;
        }

        void LerVersoes()
        {
            if (PastaJogo == null) return;
            string dll = Path.Combine(PastaJogo, "version.dll");
            LoaderInstalado = File.Exists(dll);
            string log = ModsJogo == null ? null : Path.Combine(ModsJogo, "modloader.log");
            try
            {
                if (log != null && File.Exists(log))
                {
                    using (StreamReader r = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            string l = r.ReadLine();
                            if (l == null) break;
                            Match m = Regex.Match(l, @"Mod Loader ([0-9][0-9A-Za-z.\-]*)");
                            if (m.Success && VersaoLoader == null) VersaoLoader = m.Groups[1].Value;
                            m = Regex.Match(l, @"Dirt Town ([0-9][0-9.]*)\s+\(?([0-9a-f]{12})");
                            if (m.Success && BuildJogo == null) { VersaoJogo = m.Groups[1].Value; BuildJogo = m.Groups[2].Value; }
                        }
                    }
                }
            }
            catch { }
            try
            {
                // o dirttown.log e o mais novo: e escrito a cada vez que o jogo abre
                string dl = Path.Combine(Raiz, "dirttown.log");
                if (File.Exists(dl))
                    using (StreamReader r = new StreamReader(new FileStream(dl, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                        for (int i = 0; i < 12; i++)
                        {
                            string l = r.ReadLine();
                            if (l == null) break;
                            Match m = Regex.Match(l, @"^Dirt Town ([0-9][0-9.]*) \(([0-9a-f]{12})\)");
                            if (m.Success) { VersaoJogo = m.Groups[1].Value; BuildJogo = m.Groups[2].Value; break; }
                        }
            }
            catch { }
            if (LoaderInstalado && VersaoLoader == null)
            {
                try
                {
                    FileVersionInfo v = FileVersionInfo.GetVersionInfo(dll);
                    VersaoLoader = !string.IsNullOrEmpty(v.ProductVersion) ? v.ProductVersion : v.FileVersion;
                }
                catch { }
            }
        }

        public bool JogoAberto()
        {
            if (JogoAbertoTeste.HasValue) return JogoAbertoTeste.Value;
            try { return Process.GetProcessesByName("dirttown").Length > 0; } catch { return false; }
        }

        public void Registrar(string texto)
        {
            try
            {
                Directory.CreateDirectory(Dados);
                File.AppendAllText(Path.Combine(Dados, "registro.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + texto + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }

        public string BasePara(Local l) { return l == Local.Jogo ? ModsJogo : l == Local.Perfil ? ModsPerfil : OficinaPerfil; }

        // ------------------------------------------------------------------ leitura
        public List<Parte> LerPartes()
        {
            HashSet<string> off = LerModOff();
            List<Parte> r = new List<Parte>();
            if (ModsPerfil != null) r.AddRange(LerPasta(ModsPerfil, Local.Perfil, off));
            if (ModsJogo != null) r.AddRange(LerPasta(ModsJogo, Local.Jogo, off));
            if (OficinaPerfil != null) r.AddRange(LerPasta(OficinaPerfil, Local.Oficina, off));
            return r;
        }

        List<Parte> LerPasta(string pasta, Local onde, HashSet<string> off)
        {
            List<Parte> r = new List<Parte>();
            if (!Directory.Exists(pasta)) return r;
            foreach (string sub in Directory.GetDirectories(pasta).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string nome = Path.GetFileName(sub);
                if (nome.StartsWith(".")) continue;
                string arq = Path.Combine(sub, "mod.toml");
                if (!File.Exists(arq)) continue;
                Parte p = new Parte();
                p.Onde = onde; p.Pasta = sub; p.NomePasta = nome;
                p.NomeBase = onde == Local.Jogo && nome.StartsWith("_") ? nome.TrimStart('_') : nome;
                p.DesligadoPasta = onde == Local.Jogo && nome.StartsWith("_");
                ModToml t;
                try { t = ModToml.Ler(arq); }
                catch (Exception e) { t = new ModToml(); p.Descricao = "mod.toml ilegível: " + e.Message; }
                p.Oficial = onde != Local.Jogo || t.Pega("format") == "2";
                p.Id = t.Pega("id") ?? p.NomeBase;
                p.Nome = t.Pega("name") ?? p.NomeBase;
                p.Autor = t.Pega("author");
                p.Versao = t.Pega("version");
                if (t.SemVer != null) p.Versao = (p.Versao == null ? "" : p.Versao + " ") + "(" + t.SemVer + ")";
                if (p.Descricao == null) p.Descricao = t.Pega("description");
                p.Itens = t.Itens; p.Jogos = t.Jogos;
                if (onde == Local.Jogo)
                {
                    string en = t.Pega("enabled");
                    p.DesligadoToml = en != null && en.Equals("false", StringComparison.OrdinalIgnoreCase);
                }
                else p.DesligadoJogo = off.Contains(p.Id);
                string ml = Path.Combine(sub, ".modloader");
                if (onde == Local.Perfil && File.Exists(ml))
                {
                    try
                    {
                        string primeira = File.ReadAllLines(ml).FirstOrDefault() ?? "";
                        int k = primeira.IndexOf(" from ", StringComparison.Ordinal);
                        if (k >= 0) p.OrigemModLoader = primeira.Substring(k + 6).Trim();
                    }
                    catch { }
                }
                p.Foto = AcharFoto(p);
                r.Add(p);
            }
            return r;
        }

        static readonly string[] ExtFoto = { ".jpg", ".jpeg", ".png" };

        static string AcharFoto(Parte p)
        {
            List<string> nomes = new List<string>();
            nomes.AddRange(p.Itens); nomes.Add(p.Id); nomes.Add(p.NomeBase);
            foreach (string n in nomes)
                foreach (string e in ExtFoto)
                {
                    string f = Path.Combine(p.Pasta, n + e);
                    if (File.Exists(f)) return f;
                }
            try
            {
                foreach (string f in Directory.GetFiles(p.Pasta, "*.*", p.Onde == Local.Jogo ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                    if (ExtFoto.Contains(Path.GetExtension(f).ToLowerInvariant())) return f;
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ juntar as partes de um mesmo mod
        public List<Grupo> Agrupar(List<Parte> partes)
        {
            List<Parte> locais = partes.Where(p => p.Onde != Local.Oficina).ToList();
            int[] pai = new int[locais.Count];
            for (int i = 0; i < pai.Length; i++) pai[i] = i;
            Func<int, int> raiz = null;
            raiz = i => pai[i] == i ? i : (pai[i] = raiz(pai[i]));
            Action<int, int> unir = (a, b) => { int x = raiz(a), y = raiz(b); if (x != y) pai[y] = x; };

            for (int i = 0; i < locais.Count; i++)
            {
                Parte a = locais[i];
                for (int j = 0; j < locais.Count; j++)
                {
                    if (i == j) continue;
                    Parte b = locais[j];
                    // 1) copia oficial feita pelo Mod Loader (.modloader diz de onde veio)
                    if (a.Onde == Local.Perfil && a.OrigemModLoader != null && b.Onde == Local.Jogo
                        && NomeDepoisDeMods(a.OrigemModLoader) == b.NomeBase.ToLowerInvariant()) unir(i, j);
                    // 2) jogo\<id>_algo junto com perfil\<id> (ex.: hipshot_624p_driver e hipshot_624p)
                    if (a.Onde == Local.Perfil && b.Onde == Local.Jogo
                        && (b.NomeBase.Equals(a.Id, StringComparison.OrdinalIgnoreCase)
                            || b.NomeBase.StartsWith(a.Id + "_", StringComparison.OrdinalIgnoreCase))) unir(i, j);
                    // 3) mods do Mod Loader com o mesmo comeco de nome ("MotoWorks - ...")
                    if (a.Onde == Local.Jogo && b.Onde == Local.Jogo)
                    {
                        string pa = Prefixo(a.Nome), pb = Prefixo(b.Nome);
                        if (pa != null && pa == pb) unir(i, j);
                    }
                }
            }
            // 4) mod do Mod Loader que traz arquivo com o nome de um mod oficial (perfis e modelos das motos)
            for (int i = 0; i < locais.Count; i++)
            {
                if (locais[i].Onde != Local.Jogo) continue;
                List<string> arquivos = NomesDeArquivos(locais[i].Pasta);
                for (int j = 0; j < locais.Count; j++)
                {
                    Parte b = locais[j];
                    if (b.Onde != Local.Perfil || b.Id.Length < 5) continue;
                    string id = b.Id.ToLowerInvariant();
                    if (arquivos.Any(f => f == id || f.StartsWith(id + "_") || f.StartsWith(id + "."))) unir(i, j);
                }
            }
            // 5) o que foi instalado junto pelo gerenciador
            foreach (List<string> pacote in LerInstalacoes())
            {
                List<int> idx = new List<int>();
                foreach (string item in pacote)
                    for (int k = 0; k < locais.Count; k++)
                        if ((locais[k].Onde == Local.Jogo ? "jogo:" : "perfil:") + locais[k].NomeBase.ToLowerInvariant() == item.ToLowerInvariant()) idx.Add(k);
                for (int k = 1; k < idx.Count; k++) unir(idx[0], idx[k]);
            }

            Dictionary<int, Grupo> grupos = new Dictionary<int, Grupo>();
            List<Grupo> r = new List<Grupo>();
            for (int i = 0; i < locais.Count; i++)
            {
                int k = raiz(i);
                Grupo g;
                if (!grupos.TryGetValue(k, out g)) { g = new Grupo(); grupos[k] = g; r.Add(g); }
                g.Partes.Add(locais[i]);
            }
            foreach (Parte p in partes.Where(x => x.Onde == Local.Oficina))
            {
                Grupo g = new Grupo(); g.Partes.Add(p); r.Add(g);
            }
            foreach (Grupo g in r) Completar(g);
            return r.OrderBy(g => g.Oficina ? 1 : 0).ThenBy(g => g.Nome, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        void Completar(Grupo g)
        {
            g.Partes = g.Partes.OrderBy(p => p.Onde == Local.Perfil ? 0 : 1).ThenBy(p => p.NomeBase, StringComparer.OrdinalIgnoreCase).ToList();
            Parte principal = g.Partes[0];
            string prefixo = null;
            List<Parte> doJogo = g.Partes.Where(p => p.Onde == Local.Jogo).ToList();
            if (doJogo.Count >= 2)
            {
                prefixo = Prefixo(doJogo[0].Nome);
                if (prefixo != null && doJogo.All(p => Prefixo(p.Nome) == prefixo))
                {
                    principal = doJogo[0];
                    prefixo = doJogo[0].Nome.Substring(0, doJogo[0].Nome.IndexOf(" - ", StringComparison.Ordinal)).Trim();
                }
                else prefixo = null;
            }
            else if (g.Partes.Count > 1 && doJogo.Count == 1
                     && (g.Partes.Count(p => p.Onde == Local.Perfil) > 1 || g.Partes[0].OrigemModLoader != null))
                principal = doJogo[0];   // a copia feita pelo Mod Loader nao e a principal
            g.Nome = prefixo ?? principal.Nome;
            List<string> autores = new List<string>();
            foreach (Parte p in g.Partes) if (!string.IsNullOrEmpty(p.Autor) && !autores.Contains(p.Autor)) autores.Add(p.Autor);
            g.Autor = autores.Count == 0 ? "(sem autor no mod.toml)" : string.Join(", ", autores.ToArray());
            g.Versao = principal.Versao ?? "?";
            g.Foto = principal.Foto;
            if (g.Foto == null) foreach (Parte p in g.Partes) if (p.Foto != null) { g.Foto = p.Foto; break; }
            g.Protegido = g.Partes.Any(p => Protegidos.Contains(p.NomeBase) && !Destravados.Contains(p.NomeBase));
            g.ForaDaVersao = BuildJogo != null && g.Partes.Any(p => p.Onde == Local.Jogo && p.Jogos.Count > 0 && !p.Jogos.Contains(BuildJogo));
            g.DoUsuario = !g.Oficina && g.Partes.Any(p => p.Autor != null && p.Autor.IndexOf("Amigos do Farming", StringComparison.OrdinalIgnoreCase) >= 0);
            CompletarMultiplayer(g);
        }

        static string Prefixo(string nome)
        {
            if (nome == null) return null;
            int k = nome.IndexOf(" - ", StringComparison.Ordinal);
            return k >= 3 ? nome.Substring(0, k).Trim().ToLowerInvariant() : null;
        }

        static string NomeDepoisDeMods(string caminho)
        {
            string[] s = caminho.Replace('/', '\\').Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = s.Length - 2; i >= 0; i--)
                if (s[i].Equals("mods", StringComparison.OrdinalIgnoreCase) && i + 2 < s.Length) return s[i + 1].TrimStart('_').ToLowerInvariant();
            for (int i = 0; i + 1 < s.Length; i++)
                if (s[i].Equals("mods", StringComparison.OrdinalIgnoreCase)) return s[i + 1].TrimStart('_').ToLowerInvariant();
            return "";
        }

        static List<string> NomesDeArquivos(string pasta)
        {
            List<string> r = new List<string>();
            try
            {
                foreach (string f in Directory.GetFiles(pasta, "*", SearchOption.AllDirectories))
                    r.Add(Path.GetFileName(f).ToLowerInvariant());
            }
            catch { }
            return r;
        }

        List<List<string>> LerInstalacoes()
        {
            List<List<string>> r = new List<List<string>>();
            string arq = Path.Combine(Dados, "instalacoes.txt");
            if (!File.Exists(arq)) return r;
            foreach (string l in File.ReadAllLines(arq, Encoding.UTF8))
            {
                string[] c = l.Split('\t');
                if (c.Length < 3) continue;
                r.Add(c[2].Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList());
            }
            return r;
        }

        // ------------------------------------------------------------------ backups
        public List<EntradaBackup> LerBackups()
        {
            List<EntradaBackup> r = new List<EntradaBackup>();
            if (!Directory.Exists(Backups)) return r;
            foreach (string d in Directory.GetDirectories(Backups))
            {
                EntradaBackup e = new EntradaBackup();
                e.Pasta = d; e.Carimbo = Path.GetFileName(d);
                string nota = Path.Combine(d, "gerenciador.txt");
                if (File.Exists(nota))
                    foreach (string l in File.ReadAllLines(nota, Encoding.UTF8))
                    {
                        if (l.StartsWith("motivo=")) e.Motivo = l.Substring(7);
                        else if (l.StartsWith("nome=")) e.Nome = l.Substring(5);
                        else if (l.StartsWith("data=")) e.Data = l.Substring(5);
                    }
                foreach (string lado in new string[] { "perfil", "jogo" })
                {
                    string ld = Path.Combine(d, lado);
                    if (!Directory.Exists(ld)) continue;
                    foreach (string sub in Directory.GetDirectories(ld))
                    {
                        ParteBackup p = new ParteBackup();
                        p.Onde = lado == "jogo" ? Local.Jogo : Local.Perfil;
                        p.Pasta = sub; p.NomePasta = Path.GetFileName(sub); p.Nome = p.NomePasta;
                        string arq = Path.Combine(sub, "mod.toml");
                        if (File.Exists(arq))
                        {
                            try
                            {
                                ModToml t = ModToml.Ler(arq);
                                p.Nome = t.Pega("name") ?? p.NomePasta;
                                p.Versao = t.Pega("version");
                                Parte falsa = new Parte();
                                falsa.Pasta = sub; falsa.Onde = p.Onde; falsa.Id = t.Pega("id") ?? p.NomePasta;
                                falsa.NomeBase = p.NomePasta.TrimStart('_'); falsa.Itens = t.Itens;
                                p.Foto = AcharFoto(falsa);
                            }
                            catch { }
                        }
                        e.Partes.Add(p);
                    }
                }
                string jr = Path.Combine(d, "jogo_raiz");
                if (Directory.Exists(jr))
                    foreach (string f in Directory.GetFiles(jr))
                    {
                        ParteBackup p = new ParteBackup();
                        p.Arquivo = true; p.Onde = Local.Jogo; p.Pasta = f; p.NomePasta = Path.GetFileName(f);
                        p.Nome = p.NomePasta.Equals("version.dll", StringComparison.OrdinalIgnoreCase) ? "Dirt Town Mod Loader (version.dll)" : p.NomePasta;
                        e.Partes.Add(p);
                    }
                if (e.Partes.Count == 0) continue;
                if (e.Nome == null) e.Nome = string.Join(" + ", e.Partes.Select(x => x.Nome).Distinct().ToArray());
                if (e.Motivo == null) e.Motivo = "Versão antiga guardada pelo instalador";
                if (e.Data == null)
                {
                    DateTime dt;
                    e.Data = DateTime.TryParseExact(e.Carimbo.Length >= 17 ? e.Carimbo.Substring(0, 17) : e.Carimbo, "yyyy-MM-dd_HHmmss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out dt) ? dt.ToString("yyyy-MM-dd HH:mm:ss") : e.Carimbo;
                }
                r.Add(e);
            }
            return r.OrderByDescending(x => x.Carimbo, StringComparer.Ordinal).ToList();
        }

        string carimboUsado;
        public string NovaPastaBackup()
        {
            string c = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
            string p = Path.Combine(Backups, c);
            int n = 2;
            while (Directory.Exists(p) || p == carimboUsado) p = Path.Combine(Backups, c + "_" + (n++));
            carimboUsado = p;
            return p;
        }

        // ------------------------------------------------------------------ settings.machine.toml ([[mod_off]])
        public HashSet<string> LerModOff()
        {
            HashSet<string> r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Settings == null || !File.Exists(Settings)) return r;
            string[] l = File.ReadAllText(Settings, Encoding.UTF8).Replace("\r", "").Split('\n');
            for (int i = 0; i + 1 < l.Length; i++)
                if (l[i].Trim() == "[[mod_off]]")
                {
                    Match m = Regex.Match(l[i + 1], @"^\s*id\s*=\s*['""]([^'""]*)['""]\s*$");
                    if (m.Success) r.Add(m.Groups[1].Value);
                }
            return r;
        }

        public void GuardarCopiaSettings(Execucao ex)
        {
            if (ex.CopiaSettings != null) return;
            if (!File.Exists(Settings)) throw new IOException("Não achei o settings.machine.toml do jogo: " + Settings);
            string d = Path.Combine(Dados, "copias_settings");
            Directory.CreateDirectory(d);
            string c = Path.Combine(d, "settings.machine_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + ".toml");
            int n = 2;
            while (File.Exists(c)) c = Path.Combine(d, "settings.machine_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + "_" + (n++) + ".toml");
            File.Copy(Settings, c);
            ex.CopiaSettings = c;
            ex.Feito.Add("cópia do settings.machine.toml: " + c);
        }

        public void EditarModOff(string id, bool desligar)
        {
            byte[] bytes = File.ReadAllBytes(Settings);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string texto = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            string nl = texto.Contains("\r\n") ? "\r\n" : "\n";
            List<string> l = texto.Replace("\r\n", "\n").Split('\n').ToList();
            int achado = -1;
            for (int i = 0; i + 1 < l.Count; i++)
            {
                if (l[i].Trim() != "[[mod_off]]") continue;
                Match m = Regex.Match(l[i + 1], @"^\s*id\s*=\s*['""]([^'""]*)['""]\s*$");
                if (m.Success && m.Groups[1].Value.Equals(id, StringComparison.OrdinalIgnoreCase)) { achado = i; break; }
            }
            if (desligar)
            {
                if (achado >= 0) return;
                if (l.Count > 0 && l[l.Count - 1] == "") l.RemoveAt(l.Count - 1);
                l.Add(""); l.Add("[[mod_off]]"); l.Add("id = '" + id.Replace("'", "") + "'"); l.Add("");
            }
            else
            {
                if (achado < 0) return;
                int depois = achado + 2;
                if (depois < l.Count && l[depois].Trim() != "" && !l[depois].Trim().StartsWith("["))
                    throw new IOException("O bloco [[mod_off]] de " + id + " tem mais linhas do que o esperado. Não mexi; desligue/ligue pela tela MODS do jogo.");
                l.RemoveRange(achado, 2);
                if (achado - 1 >= 0 && l[achado - 1].Trim() == "") l.RemoveAt(achado - 1);
            }
            string novo = string.Join(nl, l.ToArray());
            byte[] saida = new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(novo)).ToArray();
            string tmp = Settings + ".adf_tmp";
            File.WriteAllBytes(tmp, saida);
            File.Copy(tmp, Settings, true);
            File.Delete(tmp);
        }

        // ------------------------------------------------------------------ mover e copiar pastas
        public static void MoverPasta(string de, string para)
        {
            string r1 = Path.GetPathRoot(Path.GetFullPath(de)), r2 = Path.GetPathRoot(Path.GetFullPath(para));
            if (string.Equals(r1, r2, StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Move(de, para); }
                catch (IOException e)
                {
                    throw new IOException("Não consegui mover " + de + ". Talvez algum arquivo esteja aberto (jogo, Explorador ou outro programa). Detalhe: " + e.Message, e);
                }
                return;
            }
            // discos diferentes: copia, confere e so entao retira a origem
            CopiarPasta(de, para);
            if (!MesmoConteudo(de, para))
            {
                try { Directory.Delete(para, true); } catch { }
                throw new IOException("A cópia de " + de + " não ficou igual a original. Nada foi retirado.");
            }
            Directory.Delete(de, true);
        }

        public static void CopiarPasta(string de, string para)
        {
            Directory.CreateDirectory(para);
            foreach (string d in Directory.GetDirectories(de, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(para, d.Substring(de.Length).TrimStart('\\', '/')));
            foreach (string f in Directory.GetFiles(de, "*", SearchOption.AllDirectories))
                File.Copy(f, Path.Combine(para, f.Substring(de.Length).TrimStart('\\', '/')), false);
        }

        static bool MesmoConteudo(string a, string b)
        {
            string[] fa = Directory.GetFiles(a, "*", SearchOption.AllDirectories);
            string[] fb = Directory.GetFiles(b, "*", SearchOption.AllDirectories);
            if (fa.Length != fb.Length) return false;
            foreach (string f in fa)
            {
                string g = Path.Combine(b, f.Substring(a.Length).TrimStart('\\', '/'));
                if (!File.Exists(g) || new FileInfo(g).Length != new FileInfo(f).Length) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ planos
        string RotuloLado(Local l) { return l == Local.Jogo ? "jogo" : "perfil"; }

        public Plano PlanoDesinstalar(Grupo g)
        {
            Plano p = new Plano();
            p.Titulo = "Desinstalar: " + g.Nome;
            if (g.Oficina) { p.Avisos.Add("Mods da Oficina saem cancelando a inscrição na página da Steam (botão Abrir na Steam)."); return p; }
            if (g.Protegido) { p.Avisos.Add(g.Nome + " está protegido. Use o botão Destravar antes, se quiser mesmo mexer nele."); return p; }
            string bk = NovaPastaBackup();
            p.Explicacao = "As pastas marcadas saem do jogo e vão para o backup (nada é apagado):\r\n" + bk;
            NotaBackup nota = new NotaBackup(); nota.Pasta = bk; nota.Motivo = "Desinstalado"; nota.Nome = g.Nome;
            foreach (Parte pt in g.Partes)
            {
                Linha l = new Linha();
                l.Texto = "Tirar " + pt.Rotulo + "  (" + pt.Tipo + ": " + pt.Nome + ")";
                AcaoMover m = new AcaoMover();
                m.Origem = pt.Pasta; m.Destino = Path.Combine(bk, RotuloLado(pt.Onde), pt.NomePasta);
                m.Nota = nota; m.Rotulo = RotuloLado(pt.Onde) + "|" + pt.NomePasta;
                l.Acoes.Add(m);
                p.Linhas.Add(l);
            }
            if (g.Partes.Any(x => x.OrigemModLoader != null))
                p.Avisos.Add("A pasta do perfil com .modloader é uma cópia que o Mod Loader faz sozinho. Se ficar só ela, o jogo continua mostrando a máquina; por isso as duas vêm marcadas.");
            if (g.Partes.Any(x => x.Onde == Local.Jogo))
                p.Avisos.Add("As opções do mod em mod_configs (arquivo .ini) ficam onde estão, para quando você restaurar.");
            p.Finais.Add(nota);
            return p;
        }

        public Plano PlanoLigar(Grupo g, bool ligar)
        {
            Plano p = new Plano();
            p.Titulo = (ligar ? "Ligar: " : "Desligar: ") + g.Nome;
            if (g.Protegido) { p.Avisos.Add(g.Nome + " está protegido. Use o botão Destravar antes, se quiser mesmo mexer nele."); return p; }
            bool usaSettings = LinhasLigar(p, g.Partes, ligar);
            p.Explicacao = ligar ? "O mod volta a carregar na próxima vez que o jogo abrir." : "O mod continua instalado, só não carrega. Para voltar, é só Ligar.";
            if (usaSettings) p.Explicacao += ExplicaSettings;
            return p;
        }

        const string ExplicaSettings = "\r\nO jogo guarda os mods desligados no settings.machine.toml (o mesmo que a tela MODS do jogo usa). Antes de mexer, faço uma cópia dele em gerenciador_mods\\copias_settings.";

        bool LinhasLigar(Plano p, IEnumerable<Parte> partes, bool ligar)
        {
            bool usaSettings = false;
            foreach (Parte pt in partes)
            {
                if (pt.Onde == Local.Jogo)
                {
                    if (ligar && pt.DesligadoToml)
                        p.Avisos.Add(pt.Rotulo + " tem \"enabled = false\" no próprio mod.toml (foi o autor que desligou). Não mudo esse arquivo.");
                    if (ligar == !pt.DesligadoPasta) continue;
                    string novo = Path.Combine(Path.GetDirectoryName(pt.Pasta), ligar ? pt.NomeBase : "_" + pt.NomeBase);
                    if (Directory.Exists(novo)) { p.Avisos.Add("Não dá para " + (ligar ? "ligar " : "desligar ") + pt.Rotulo + ": já existe a pasta " + Path.GetFileName(novo) + "."); continue; }
                    Linha l = new Linha();
                    l.Texto = (ligar ? "Ligar " : "Desligar ") + pt.Rotulo + "  (Mod Loader: renomear a pasta para " + Path.GetFileName(novo) + ")";
                    AcaoMover m = new AcaoMover(); m.Origem = pt.Pasta; m.Destino = novo;
                    l.Acoes.Add(m);
                    p.Linhas.Add(l);
                }
                else
                {
                    if (ligar == !pt.DesligadoJogo) continue;
                    Linha l = new Linha();
                    l.Texto = (ligar ? "Ligar " : "Desligar ") + pt.Rotulo + "  (lista [[mod_off]] do jogo, id '" + pt.Id + "')";
                    AcaoModOff a = new AcaoModOff(); a.Id = pt.Id; a.Desligar = !ligar;
                    l.Acoes.Add(a);
                    p.Linhas.Add(l);
                    usaSettings = true;
                }
            }
            return usaSettings;
        }

        public Plano PlanoRestaurar(EntradaBackup e)
        {
            Plano p = new Plano();
            p.Titulo = "Restaurar: " + e.Nome;
            string bkNovo = null;
            NotaBackup nota = null;
            foreach (ParteBackup pt in e.Partes)
            {
                if (pt.Arquivo)
                {
                    if (PastaJogo == null) { p.Avisos.Add("Não achei a pasta do jogo para devolver " + pt.NomePasta + "."); continue; }
                    string alvo = Path.Combine(PastaJogo, pt.NomePasta);
                    Linha la = new Linha();
                    la.Texto = "Devolver " + pt.Nome + "  ->  pasta do dirttown.exe";
                    if (File.Exists(alvo))
                    {
                        if (bkNovo == null)
                        {
                            bkNovo = NovaPastaBackup();
                            nota = new NotaBackup(); nota.Pasta = bkNovo; nota.Motivo = "Substituído ao restaurar"; nota.Nome = "";
                        }
                        if (!nota.Nome.Contains(pt.Nome)) nota.Nome += (nota.Nome.Length == 0 ? "versões que estavam instaladas: " : ", ") + pt.Nome;
                        AcaoMoverArquivo a0 = new AcaoMoverArquivo();
                        a0.Origem = alvo; a0.Destino = Path.Combine(bkNovo, "jogo_raiz", pt.NomePasta); a0.Nota = nota; a0.Rotulo = "jogo_raiz|" + pt.NomePasta;
                        la.Acoes.Add(a0);
                        la.Texto += "  - o que está instalado agora vai para um novo backup";
                    }
                    AcaoMoverArquivo a1 = new AcaoMoverArquivo(); a1.Origem = pt.Pasta; a1.Destino = alvo;
                    la.Acoes.Add(a1);
                    p.Linhas.Add(la);
                    continue;
                }
                string baseDir = BasePara(pt.Onde);
                if (baseDir == null) { p.Avisos.Add("Não achei a pasta de destino de " + pt.NomePasta + "."); continue; }
                string destino = Path.Combine(baseDir, pt.NomePasta);
                string nomeBase = pt.NomePasta.TrimStart('_');
                Linha l = new Linha();
                l.Texto = "Devolver " + RotuloLado(pt.Onde) + "\\" + pt.NomePasta + "  (" + pt.Nome + (pt.Versao != null ? ", versão " + pt.Versao : "") + ")";
                List<string> existentes = new List<string>();
                foreach (string cand in new string[] { nomeBase, "_" + nomeBase })
                    if (pt.Onde == Local.Jogo || cand == nomeBase)
                        if (Directory.Exists(Path.Combine(baseDir, cand))) existentes.Add(cand);
                if (existentes.Count > 0)
                {
                    if (bkNovo == null)
                    {
                        bkNovo = NovaPastaBackup();
                        nota = new NotaBackup(); nota.Pasta = bkNovo; nota.Motivo = "Substituído ao restaurar"; nota.Nome = "";
                    }
                    foreach (string ex in existentes)
                    {
                        string nomeAtual = ex;
                        try { nomeAtual = ModToml.Ler(Path.Combine(baseDir, ex, "mod.toml")).Pega("name") ?? ex; } catch { }
                        if (!nota.Nome.Contains(nomeAtual)) nota.Nome += (nota.Nome.Length == 0 ? "versões que estavam instaladas: " : ", ") + nomeAtual;
                        AcaoMover m0 = new AcaoMover();
                        m0.Origem = Path.Combine(baseDir, ex); m0.Destino = Path.Combine(bkNovo, RotuloLado(pt.Onde), ex);
                        m0.Nota = nota; m0.Rotulo = RotuloLado(pt.Onde) + "|" + ex;
                        l.Acoes.Add(m0);
                    }
                    l.Texto += "  - a que está instalada agora vai para um novo backup";
                }
                AcaoMover m = new AcaoMover(); m.Origem = pt.Pasta; m.Destino = destino;
                l.Acoes.Add(m);
                p.Linhas.Add(l);
            }
            p.Explicacao = "As pastas marcadas voltam para o jogo." + (bkNovo != null ? "\r\nO que estiver instalado no lugar vai antes para: " + bkNovo : "");
            if (nota != null) p.Finais.Add(nota);
            AcaoArrumarBackup arr = new AcaoArrumarBackup(); arr.Pasta = e.Pasta;
            p.Finais.Add(arr);
            return p;
        }

        // ------------------------------------------------------------------ instalar (mesma regra do instalador .ps1)
        public Plano PlanoInstalar(IEnumerable<string> itens)
        {
            Plano p = new Plano();
            p.Titulo = "Instalar mods";
            // sobras de uma vez em que o programa foi fechado no meio (so as pastas temporarias dele mesmo)
            try
            {
                foreach (string velha in Directory.GetDirectories(Path.GetTempPath(), "adf_gerenciador_*"))
                    if (Directory.GetCreationTime(velha) < DateTime.Now.AddHours(-6)) Directory.Delete(velha, true);
            }
            catch { }
            string tmpBase = Path.Combine(Path.GetTempPath(), "adf_gerenciador_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            p.Limpeza = () => { try { if (Directory.Exists(tmpBase)) Directory.Delete(tmpBase, true); } catch { } };
            string bk = NovaPastaBackup();
            NotaBackup nota = new NotaBackup(); nota.Pasta = bk; nota.Motivo = "Substituído na instalação"; nota.Nome = "versões antigas";
            HashSet<string> off = LerModOff();
            HashSet<string> destinosUsados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<AcaoRegistrarInstalacao> registros = new List<AcaoRegistrarInstalacao>();
            List<string> nomesAntigos = new List<string>();
            bool loaderPlanejado = false;
            int n = 0;
            foreach (string item in itens)
            {
                n++;
                string nome = Path.GetFileName(item.TrimEnd('\\', '/'));
                if (!File.Exists(item) && !Directory.Exists(item)) { p.Avisos.Add(nome + ": não encontrado, pulei."); continue; }
                if (Directory.Exists(item) && (Dentro(item, ModsJogo) || Dentro(item, ModsPerfil) || Dentro(item, OficinaPerfil) || Dentro(item, Backups)))
                { p.Avisos.Add(nome + ": essa pasta já está dentro das pastas do jogo. Para devolver um backup, use RESTAURAR."); continue; }
                string origem = item;
                if (File.Exists(item))
                {
                    origem = Path.Combine(tmpBase, n.ToString());
                    string erro = Extrair(item, origem);
                    if (erro != null) { p.Avisos.Add(nome + ": " + erro); continue; }
                }
                // O Mod Loader so e instalado quando vem num pacote feito por este gerenciador (arquivo MODLOADER_ADF.txt ao lado).
                // Qualquer outro version.dll continua recusado.
                string pastaLoader = null;
                foreach (string marca in Directory.GetFiles(origem, ArquivoMarcaLoader, SearchOption.AllDirectories))
                    if (File.Exists(Path.Combine(Path.GetDirectoryName(marca), "version.dll"))) { pastaLoader = Path.GetDirectoryName(marca); break; }
                bool outroDll = Directory.GetFiles(origem, "version.dll", SearchOption.AllDirectories)
                    .Any(f => pastaLoader == null || !string.Equals(Path.GetDirectoryName(f), pastaLoader, StringComparison.OrdinalIgnoreCase));
                if (outroDll)
                { p.Avisos.Add(nome + ": traz um version.dll (o carregador de mods) que não veio de um pacote do Gerenciador. Por segurança não instalo: faça à mão, como diz o LEIA-ME dele."); continue; }
                if (pastaLoader != null && !loaderPlanejado)
                {
                    loaderPlanejado = true;
                    PlanejarModLoader(p, pastaLoader, bk, nota);
                }
                List<string> achados = new List<string>();
                AcharMods(origem, achados);
                if (achados.Count == 0)
                {
                    if (pastaLoader == null) p.Avisos.Add(nome + ": não achei nenhum mod.toml, pulei. Leia o LEIA-ME do mod.");
                    continue;
                }
                AcaoRegistrarInstalacao reg = new AcaoRegistrarInstalacao(); reg.Pacote = nome;
                foreach (string m in achados)
                {
                    ModToml t;
                    try { t = ModToml.Ler(Path.Combine(m, "mod.toml")); }
                    catch (Exception e) { p.Avisos.Add(nome + ": mod.toml ilegível em " + Path.GetFileName(m) + " (" + e.Message + ")."); continue; }
                    bool oficial = t.Pega("format") == "2";
                    string pastaMod = Path.GetFileName(m);
                    if (string.Equals(Path.GetFullPath(m).TrimEnd('\\', '/'), Path.GetFullPath(origem).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    {
                        string id = t.Pega("id");
                        pastaMod = !string.IsNullOrEmpty(id) ? id : Regex.Replace(Path.GetFileNameWithoutExtension(nome), @"[^\w\-]", "_");
                    }
                    pastaMod = Regex.Replace(pastaMod, @"[\\/:*?""<>|]", "_");
                    Local onde = oficial ? Local.Perfil : Local.Jogo;
                    string baseDir = BasePara(onde);
                    string destino = Path.Combine(baseDir, pastaMod);
                    if (!destinosUsados.Add(destino)) { p.Avisos.Add(nome + ": " + pastaMod + " aparece duas vezes; instalo só a primeira."); continue; }
                    Linha l = new Linha();
                    l.Texto = "Instalar " + (t.Pega("name") ?? pastaMod) + (t.Pega("version") != null ? " (versão " + t.Pega("version") + ")" : "")
                        + "  ->  " + RotuloLado(onde) + "\\" + pastaMod + (oficial ? "  [oficial]" : "  [Mod Loader]");
                    foreach (string ex in new string[] { pastaMod, "_" + pastaMod })
                    {
                        if (oficial && ex != pastaMod) continue;   // "_" so vale para o Mod Loader
                        string atual = Path.Combine(baseDir, ex);
                        if (!Directory.Exists(atual)) continue;
                        AcaoMover mv = new AcaoMover(); mv.Origem = atual; mv.Destino = Path.Combine(bk, RotuloLado(onde), ex);
                        mv.Nota = nota; mv.Rotulo = RotuloLado(onde) + "|" + ex;
                        l.Acoes.Add(mv);
                        l.Texto += ex == pastaMod ? "  - a versão atual vai para o backup" : "  - a versão desligada (_" + pastaMod + ") vai para o backup";
                        string nomeAtual = pastaMod;
                        try { nomeAtual = ModToml.Ler(Path.Combine(atual, "mod.toml")).Pega("name") ?? pastaMod; } catch { }
                        if (!nomesAntigos.Contains(nomeAtual)) nomesAntigos.Add(nomeAtual);
                    }
                    AcaoCopiar cp = new AcaoCopiar(); cp.Origem = m; cp.Destino = destino;
                    cp.Registrar = reg.Partes; cp.Registro = RotuloLado(onde) + ":" + pastaMod;
                    l.Acoes.Add(cp);
                    p.Linhas.Add(l);
                    string idMod = t.Pega("id");
                    if (oficial && idMod != null && off.Contains(idMod))
                        p.Avisos.Add((t.Pega("name") ?? pastaMod) + " está DESLIGADO na lista do jogo. Depois de instalar, use Ligar no cartão dele, se quiser.");
                }
                registros.Add(reg);
            }
            if (nomesAntigos.Count > 0) nota.Nome = "versões antigas: " + string.Join(", ", nomesAntigos.ToArray());
            p.Finais.Add(nota);
            p.Finais.AddRange(registros.Cast<Acao>());
            p.Explicacao = "Mod oficial (format = 2) vai para a pasta mods do perfil. Mod do Mod Loader vai para a pasta mods do jogo.\r\n"
                + "Se o mod já existir, a versão atual vai antes para: " + bk;
            return p;
        }

        public const string ArquivoMarcaLoader = "MODLOADER_ADF.txt";

        void PlanejarModLoader(Plano p, string pastaLoader, string bk, NotaBackup nota)
        {
            if (PastaJogo == null) { p.Avisos.Add("Não achei a pasta do jogo para instalar o Mod Loader."); return; }
            Dictionary<string, string> marca = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string l in File.ReadAllLines(Path.Combine(pastaLoader, ArquivoMarcaLoader), Encoding.UTF8))
            {
                int k = l.IndexOf('=');
                if (k > 0) marca[l.Substring(0, k).Trim()] = l.Substring(k + 1).Trim();
            }
            string versao, build;
            marca.TryGetValue("versao", out versao); marca.TryGetValue("jogo", out build);
            string nomeLoader = "Dirt Town Mod Loader" + (string.IsNullOrEmpty(versao) ? "" : " " + versao);
            string novo = Path.Combine(pastaLoader, "version.dll");
            string atual = Path.Combine(PastaJogo, "version.dll");
            if (File.Exists(atual) && MesmoArquivo(atual, novo))
            {
                p.Avisos.Add(nomeLoader + " já está instalado (é o mesmo arquivo do pacote). Nada a fazer com ele.");
                return;
            }
            Linha l2 = new Linha();
            l2.Texto = "Instalar " + nomeLoader + "  ->  version.dll ao lado do dirttown.exe" + (File.Exists(atual) ? "  - o version.dll atual vai para o backup" : "");
            if (File.Exists(atual))
            {
                AcaoMoverArquivo mv = new AcaoMoverArquivo();
                mv.Origem = atual; mv.Destino = Path.Combine(bk, "jogo_raiz", "version.dll"); mv.Nota = nota; mv.Rotulo = "jogo_raiz|version.dll";
                l2.Acoes.Add(mv);
            }
            AcaoCopiarArquivo cp = new AcaoCopiarArquivo(); cp.Origem = novo; cp.Destino = atual;
            l2.Acoes.Add(cp);
            p.Linhas.Insert(0, l2);
            if (!string.IsNullOrEmpty(build) && BuildJogo != null && build != BuildJogo)
                p.Avisos.Add("O Mod Loader do pacote foi feito com o jogo na versão " + build + ", e este PC está com " + BuildJogo
                    + ". Os dois PCs precisam estar na mesma versão; se não estiverem, os mods do Mod Loader se desligam sozinhos.");
        }

        static bool MesmoArquivo(string a, string b)
        {
            FileInfo fa = new FileInfo(a), fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            byte[] x = File.ReadAllBytes(a), y = File.ReadAllBytes(b);
            for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }

        static bool Dentro(string pasta, string base_)
        {
            if (base_ == null) return false;
            string a = Path.GetFullPath(pasta).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string b = Path.GetFullPath(base_).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
        }

        static void AcharMods(string pasta, List<string> r)
        {
            if (File.Exists(Path.Combine(pasta, "mod.toml"))) { r.Add(pasta); return; }
            foreach (string sub in Directory.GetDirectories(pasta).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) AcharMods(sub, r);
        }

        static string Extrair(string arquivo, string destino)
        {
            Directory.CreateDirectory(destino);
            string raizDestino = Path.GetFullPath(destino).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (arquivo.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using (FileStream fs = File.OpenRead(arquivo))
                    using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
                    {
                        foreach (ZipArchiveEntry e in z.Entries)
                        {
                            string rel = e.FullName.Replace('\\', '/');
                            string alvo = Path.GetFullPath(Path.Combine(destino, rel.Replace('/', Path.DirectorySeparatorChar)));
                            if (!alvo.StartsWith(raizDestino, StringComparison.OrdinalIgnoreCase))
                                return "o zip tem um caminho que sai da pasta (" + e.FullName + "). Por segurança, não instalo.";
                            if (rel.EndsWith("/")) { Directory.CreateDirectory(alvo); continue; }
                            Directory.CreateDirectory(Path.GetDirectoryName(alvo));
                            using (Stream s = e.Open())
                            using (FileStream o = File.Create(alvo)) s.CopyTo(o);
                        }
                    }
                    return null;
                }
                catch (InvalidDataException) { return "o zip parece estragado. Baixe de novo."; }
                catch (Exception e) { return "não consegui abrir o zip (" + e.Message + ")."; }
            }
            // .7z e .rar: o tar.exe do proprio Windows 10/11
            try
            {
                string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
                if (!File.Exists(tar)) return "esse tipo de arquivo precisa ser extraído antes. Extraia e arraste a PASTA.";
                ProcessStartInfo psi = new ProcessStartInfo(tar, "-xf \"" + arquivo + "\" -C \"" + destino + "\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                using (Process pr = Process.Start(psi))
                {
                    if (!pr.WaitForExit(120000)) { try { pr.Kill(); } catch { } return "demorou demais para extrair."; }
                    if (pr.ExitCode != 0) return "não consegui abrir este arquivo. Extraia com o Windows e arraste a PASTA.";
                }
                foreach (string f in Directory.GetFiles(destino, "*", SearchOption.AllDirectories))
                    if (!Path.GetFullPath(f).StartsWith(raizDestino, StringComparison.OrdinalIgnoreCase)) return "o arquivo tem caminhos estranhos. Não instalo.";
                return null;
            }
            catch (Exception e) { return "não consegui abrir este arquivo (" + e.Message + "). Extraia e arraste a PASTA."; }
        }

        // ------------------------------------------------------------------ configuracoes do proprio gerenciador
        Dictionary<string, string> LerChaves(string arquivo)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string arq = Path.Combine(Dados, arquivo);
            if (!File.Exists(arq)) return d;
            foreach (string l in File.ReadAllLines(arq, Encoding.UTF8))
            {
                int k = l.IndexOf('=');
                if (k > 0 && !l.StartsWith("#")) d[l.Substring(0, k).Trim()] = l.Substring(k + 1).Trim();
            }
            return d;
        }

        void GravarChaves(string arquivo, Dictionary<string, string> d, string cabecalho)
        {
            Directory.CreateDirectory(Dados);
            List<string> l = new List<string>();
            l.Add("# " + cabecalho);
            foreach (KeyValuePair<string, string> kv in d.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)) l.Add(kv.Key + "=" + kv.Value);
            File.WriteAllLines(Path.Combine(Dados, arquivo), l.ToArray(), new UTF8Encoding(false));
        }

        public string Config(string chave)
        {
            string v;
            return LerChaves("config.txt").TryGetValue(chave, out v) ? v : null;
        }

        public void GravarConfig(string chave, string valor)
        {
            Dictionary<string, string> d = LerChaves("config.txt");
            d[chave] = valor;
            GravarChaves("config.txt", d, "Opcoes do Gerenciador de Mods do Dirt Town");
        }

        // ------------------------------------------------------------------ multiplayer
        // O que ja se sabe (anotado no projeto): MotoWorks e so single-player.
        static readonly Dictionary<string, string> MPConhecido = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "hipshot_moto_rejoin", "single" }, { "hipshot_moto_ride", "single" },
            { "hipshot_moto_station_preview", "single" }, { "hipshot_moto_voice", "single" },
        };

        // Paginas do Nexus anotadas no projeto em 18/12
        static readonly Dictionary<string, string> LinkConhecido = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "adf_cambio_geral", "https://www.nexusmods.com/dirttown/mods/514" },
            { "hipshot_moto_rejoin", "https://www.nexusmods.com/dirttown/mods/433" },
            { "hipshot_yz250", "https://www.nexusmods.com/dirttown/mods/433" },
            { "xj_overland", "https://www.nexusmods.com/dirttown/mods/420" },
            { "hipshot_624p", "https://www.nexusmods.com/dirttown/mods/484" },
            { "cargo_prancha", "https://www.nexusmods.com/dirttown/mods/504" },
        };
        public const string LinkModLoader = "https://www.nexusmods.com/dirttown/mods/87";

        public static readonly string[] OpcoesMP = { "auto", "steam", "ok", "naotestado", "single" };

        public static string TextoMP(string mp)
        {
            switch (mp)
            {
                case "auto": return "MP: O JOGO ENVIA";
                case "steam": return "MP: ASSINAR NA STEAM";
                case "ok": return "MP: FUNCIONA";
                case "single": return "SÓ SINGLE-PLAYER";
                default: return "MP: NÃO TESTADO";
            }
        }

        public static string ExplicaMP(string mp)
        {
            switch (mp)
            {
                case "auto": return "Mod oficial: quem hospeda passa o mod para o amigo na hora de entrar (download and join).";
                case "steam": return "Mod da Oficina: o amigo assina o mesmo mod na Steam antes de entrar.";
                case "ok": return "Testado no multiplayer: funciona. Cada um instala no próprio PC.";
                case "single": return "Só single-player: desligue antes de jogar com o amigo (botão Modo multiplayer).";
                default: return "Ainda não testado no multiplayer. Mod do Mod Loader: cada um instala no próprio PC.";
            }
        }

        void CompletarMultiplayer(Grupo g)
        {
            Dictionary<string, string> marcado = LerChaves("multiplayer.txt");
            string v = null;
            foreach (Parte p in g.Partes) if (marcado.TryGetValue(p.NomeBase, out v)) { g.MPMarcadoAMao = true; break; }
            if (v == null) foreach (Parte p in g.Partes) if (MPConhecido.TryGetValue(p.NomeBase, out v)) break;
            if (v == null)
            {
                if (g.Oficina) v = "steam";
                else if (!g.TemModLoader && !g.Partes.Any(p => p.OrigemModLoader != null)) v = "auto";
                else v = "naotestado";
            }
            g.MP = v;
            Dictionary<string, string> links = LerChaves("links.txt");
            string l = null;
            foreach (Parte p in g.Partes) if (links.TryGetValue(p.NomeBase, out l)) break;
            if (l == null) foreach (Parte p in g.Partes) if (LinkConhecido.TryGetValue(p.NomeBase, out l)) break;
            if (l == null && g.Oficina) l = "https://steamcommunity.com/sharedfiles/filedetails/?id=" + g.Partes[0].NomePasta;
            g.Link = l ?? "";
        }

        public void MarcarMultiplayer(Grupo g, string valor)
        {
            Dictionary<string, string> d = LerChaves("multiplayer.txt");
            foreach (Parte p in g.Partes)
            {
                if (valor == null) d.Remove(p.NomeBase); else d[p.NomeBase] = valor;
            }
            GravarChaves("multiplayer.txt", d, "Multiplayer marcado a mao: auto, steam, ok, naotestado, single");
            Registrar("multiplayer de " + g.Nome + ": " + (valor ?? "automatico"));
        }

        public void GravarLink(Grupo g, string link)
        {
            Dictionary<string, string> d = LerChaves("links.txt");
            d[g.Chave] = (link ?? "").Trim();
            GravarChaves("links.txt", d, "Links dos mods para a lista do pacote");
        }

        // ------------------------------------------------------------------ modo multiplayer
        public string ArquivoModoMP { get { return Path.Combine(Dados, "modo_multiplayer.txt"); } }
        public bool ModoMPLigado { get { return File.Exists(ArquivoModoMP); } }

        public Plano PlanoModoMultiplayer(List<Grupo> grupos, bool entrar)
        {
            Plano p = new Plano();
            AcaoModoMP fim = new AcaoModoMP(); fim.Entrar = entrar;
            bool usaSettings = false;
            if (entrar)
            {
                p.Titulo = "Modo multiplayer: desligar o que é só single-player";
                List<Parte> partes = new List<Parte>();
                foreach (Grupo g in grupos)
                {
                    if (g.MP != "single" || g.NenhumLigado) continue;
                    if (g.Protegido) { p.Avisos.Add(g.Nome + " está marcado como só single-player, mas está protegido: fica como está."); continue; }
                    partes.AddRange(g.Partes.Where(x => x.Ligado));
                }
                usaSettings = LinhasLigar(p, partes, false);
                fim.Partes = partes.Select(x => x.Onde + "|" + x.NomeBase + "|" + x.Id).ToList();
                foreach (Grupo g in grupos.Where(x => x.MP == "naotestado" && !x.NenhumLigado))
                    p.Avisos.Add(g.Nome + " ainda não foi testado no multiplayer e continua ligado.");
                p.Explicacao = "Desliga os mods marcados como SÓ SINGLE-PLAYER. Depois de jogar, clique em \"Sair do modo multiplayer\" para ligar de novo só estes.";
                if (p.Linhas.Count == 0) p.Avisos.Insert(0, "Nenhum mod ligado está marcado como só single-player. Não precisa desligar nada.");
            }
            else
            {
                p.Titulo = "Sair do modo multiplayer: ligar de novo";
                List<string> anotados = File.Exists(ArquivoModoMP) ? File.ReadAllLines(ArquivoModoMP, Encoding.UTF8).Where(x => !x.StartsWith("#") && x.Trim() != "").ToList() : new List<string>();
                List<Parte> todas = LerPartes();
                List<Parte> religar = new List<Parte>();
                foreach (string a in anotados)
                {
                    string[] c = a.Split('|');
                    Parte pt = todas.FirstOrDefault(x => c.Length >= 2 && x.Onde.ToString() == c[0] && x.NomeBase.Equals(c[1], StringComparison.OrdinalIgnoreCase));
                    if (pt != null && !pt.Ligado) religar.Add(pt);
                }
                usaSettings = LinhasLigar(p, religar, true);
                p.Explicacao = "Liga de novo os mods que o modo multiplayer desligou.";
                if (p.Linhas.Count == 0) p.Avisos.Insert(0, "Os mods que o modo multiplayer desligou já estão ligados (ou foram tirados).");
                p.BotaoOk = "Ligar de novo";
            }
            if (usaSettings) p.Explicacao += ExplicaSettings;
            p.Finais.Add(fim);
            return p;
        }

        // ------------------------------------------------------------------ pacote para o amigo
        public static string PastaPacotesPadrao
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Dirt Town - Pacotes de mods"); }
        }

        public string PastaPacotes
        {
            get { string c = Config("pasta_pacotes"); return string.IsNullOrEmpty(c) ? PastaPacotesPadrao : c; }
        }

        // No zip vao so os arquivos dos SEUS mods que o jogo nao passa sozinho (Mod Loader).
        // Os de outros autores vao como nome + link, para o amigo baixar da fonte oficial.
        public static string ComoVai(Grupo g)
        {
            if (g.MP == "single") return "Fica de fora (só single-player)";
            if (g.DoUsuario && g.TemModLoader) return "Arquivos no zip";
            if (g.Oficina) return "Assinar na Steam (link)";
            if (!g.TemModLoader) return "O jogo envia (vai na lista)";
            return "Baixar e instalar (link na lista)";
        }

        public string TextoLista(List<Grupo> escolhidos, string arquivoZip) { return TextoLista(escolhidos, arquivoZip, false); }

        public string TextoLista(List<Grupo> escolhidos, string arquivoZip, bool loaderNoPacote)
        {
            StringBuilder sb = new StringBuilder();
            string nl = "\r\n";
            sb.Append("MODS DO DIRT TOWN PARA JOGAR JUNTO - Amigos do Farming" + nl);
            sb.Append("Lista criada em " + DateTime.Now.ToString("dd/MM/yyyy HH:mm")
                + (VersaoJogo != null ? "  |  Dirt Town " + VersaoJogo + " (" + BuildJogo + ")" : "")
                + (LoaderInstalado ? "  |  Mod Loader " + (VersaoLoader ?? "?") : "") + nl);
            sb.Append("O jogo precisa estar na MESMA versão nos dois PCs." + nl + nl);

            Func<Grupo, string> linha = g =>
            {
                string v = g.Versao != null && g.Versao != "?" ? " (versão " + g.Versao + ")" : "";
                string autor = g.Autor != null && !g.Autor.StartsWith("(") ? " - " + g.Autor : "";
                string link = string.IsNullOrEmpty(g.Link) ? "    (sem link: procure pelo nome na Oficina da Steam ou no Nexus Mods)" : "    " + g.Link;
                return "- " + g.Nome + v + autor + nl + link + nl;
            };
            List<Grupo> noZip = escolhidos.Where(g => ComoVai(g) == "Arquivos no zip").ToList();
            List<Grupo> steam = escolhidos.Where(g => ComoVai(g).StartsWith("Assinar")).ToList();
            List<Grupo> baixar = escolhidos.Where(g => ComoVai(g).StartsWith("Baixar")).ToList();
            List<Grupo> envia = escolhidos.Where(g => ComoVai(g).StartsWith("O jogo envia")).ToList();
            List<Grupo> fora = escolhidos.Where(g => ComoVai(g).StartsWith("Fica de fora")).ToList();
            int n = 1;
            if (loaderNoPacote)
            {
                sb.Append(n++ + ") O DIRT TOWN MOD LOADER " + (VersaoLoader ?? "") + " JÁ VEM NESTE PACOTE" + nl);
                sb.Append("    O Gerenciador instala junto com os mods. Não precisa baixar nem criar conta no Nexus." + nl);
                sb.Append("    (Página oficial, se quiser: " + LinkModLoader + ")" + nl + nl);
            }
            else if (noZip.Count + baixar.Count > 0)
            {
                sb.Append(n++ + ") PRECISA DO DIRT TOWN MOD LOADER " + (VersaoLoader ?? "4.0.5") + " OU MAIS NOVO" + nl);
                sb.Append("    " + LinkModLoader + nl + "    Instale seguindo o LEIA-ME dele (o arquivo version.dll vai ao lado do dirttown.exe)." + nl + nl);
            }
            if (noZip.Count > 0)
            {
                sb.Append(n++ + ") JÁ VEM NESTE PACOTE" + (arquivoZip != null ? " (" + Path.GetFileName(arquivoZip) + ")" : "") + nl);
                sb.Append("    Abra o Gerenciador de Mods (vem junto) e arraste o zip para a janela." + nl);
                foreach (Grupo g in noZip) sb.Append(linha(g));
                sb.Append(nl);
            }
            if (steam.Count > 0)
            {
                sb.Append(n++ + ") ASSINE NA OFICINA DA STEAM ANTES DE ENTRAR" + nl);
                foreach (Grupo g in steam) sb.Append(linha(g));
                sb.Append(nl);
            }
            if (baixar.Count > 0)
            {
                sb.Append(n++ + ") BAIXE E INSTALE NO SEU PC (mods do Mod Loader: o jogo não passa sozinho)" + nl);
                foreach (Grupo g in baixar) sb.Append(linha(g));
                sb.Append(nl);
            }
            if (envia.Count > 0)
            {
                sb.Append(n++ + ") O JOGO ENVIA SOZINHO NA HORA DE ENTRAR (download and join)" + nl);
                sb.Append("    Não precisa instalar. O link é só se quiser ter no seu PC." + nl);
                foreach (Grupo g in envia) sb.Append(linha(g));
                sb.Append(nl);
            }
            if (fora.Count > 0)
            {
                sb.Append("FICAM DE FORA NO MULTIPLAYER (só single-player)" + nl);
                foreach (Grupo g in fora) sb.Append("- " + g.Nome + nl);
                sb.Append(nl);
            }
            List<Grupo> naoTestados = escolhidos.Where(g => g.MP == "naotestado" && !ComoVai(g).StartsWith("Fica")).ToList();
            if (naoTestados.Count > 0)
                sb.Append("Ainda não testados no multiplayer: " + string.Join(", ", naoTestados.Select(g => g.Nome).ToArray()) + "." + nl);
            return sb.ToString();
        }

        public string CriarPacote(List<Grupo> escolhidos, string pasta, string exeGerenciador) { return CriarPacote(escolhidos, pasta, exeGerenciador, false); }

        public string CriarPacote(List<Grupo> escolhidos, string pasta, string exeGerenciador, bool levarLoader)
        {
            string dllLoader = PastaJogo == null ? null : Path.Combine(PastaJogo, "version.dll");
            if (levarLoader && (dllLoader == null || !File.Exists(dllLoader))) levarLoader = false;
            Directory.CreateDirectory(pasta);
            string carimbo = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
            string zip = Path.Combine(pasta, "Pacote_Dirt_Town_" + carimbo + ".zip");
            int k = 2;
            while (File.Exists(zip)) zip = Path.Combine(pasta, "Pacote_Dirt_Town_" + carimbo + "_" + (k++) + ".zip");
            string lista = TextoLista(escolhidos, zip, levarLoader);
            string tmp = zip + ".criando";
            if (File.Exists(tmp)) File.Delete(tmp);
            try
            {
                using (FileStream fs = File.Create(tmp))
                using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    Escrever(z, "LISTA_DE_MODS.txt", lista);
                    Escrever(z, "LEIA-ME_AMIGO.txt", LeiaMeAmigo(exeGerenciador != null, levarLoader));
                    if (levarLoader)
                    {
                        Copiar(z, dllLoader, "ModLoader/version.dll");
                        Escrever(z, "ModLoader/" + ArquivoMarcaLoader, "# Dirt Town Mod Loader levado pelo Gerenciador de Mods do Dirt Town - Amigos do Farming\r\n"
                            + "versao=" + (VersaoLoader ?? "") + "\r\njogo=" + (BuildJogo ?? "") + "\r\norigem=" + LinkModLoader + "\r\n");
                        Escrever(z, "ModLoader/LICENSE_DirtTownModLoader.txt", LicencaLoader);
                        Escrever(z, "ModLoader/imgui-license.txt", LicencaImGui);
                    }
                    foreach (Grupo g in escolhidos.Where(x => ComoVai(x) == "Arquivos no zip"))
                        foreach (Parte p in g.Partes)
                        {
                            // o nome sem "_": o mod chega ligado no PC do amigo
                            string raiz = (p.Onde == Local.Jogo ? "mods/" : "mods_oficiais/") + p.NomeBase + "/";
                            foreach (string f in Directory.GetFiles(p.Pasta, "*", SearchOption.AllDirectories))
                            {
                                string rel = f.Substring(p.Pasta.Length).TrimStart('\\', '/').Replace('\\', '/');
                                if (rel == ".modloader") continue;
                                Copiar(z, f, raiz + rel);
                            }
                        }
                    if (exeGerenciador != null && File.Exists(exeGerenciador))
                        Copiar(z, exeGerenciador, "Gerenciador/Gerenciador_Mods_Dirt_Town.exe");
                }
                File.Move(tmp, zip);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            File.WriteAllText(Path.Combine(pasta, "LISTA_DE_MODS_" + carimbo + ".txt"), lista, new UTF8Encoding(true));
            Registrar("pacote para o amigo criado: " + zip + " (" + escolhidos.Count + " mods)");
            return zip;
        }

        static void Copiar(ZipArchive z, string arquivo, string nome)
        {
            ZipArchiveEntry e = z.CreateEntry(nome, CompressionLevel.Optimal);
            e.LastWriteTime = File.GetLastWriteTime(arquivo);
            using (FileStream f = new FileStream(arquivo, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (Stream s = e.Open()) f.CopyTo(s);
        }

        static void Escrever(ZipArchive z, string nome, string texto)
        {
            ZipArchiveEntry e = z.CreateEntry(nome, CompressionLevel.Optimal);
            using (Stream s = e.Open())
            {
                byte[] b = new UTF8Encoding(true).GetBytes(texto);
                s.Write(b, 0, b.Length);
            }
        }

        static string LeiaMeAmigo(bool comGerenciador, bool comLoader)
        {
            string nl = "\r\n";
            return "PACOTE DE MODS DO DIRT TOWN - Amigos do Farming" + nl + nl
                + "1. Leia a LISTA_DE_MODS.txt: ela diz o que assinar na Steam" + (comLoader ? "." : " e o que baixar.") + nl
                + "2. Feche o Dirt Town." + nl
                + (comGerenciador
                    ? "3. Abra Gerenciador/Gerenciador_Mods_Dirt_Town.exe (se o Windows avisar, clique em Mais informações > Executar assim mesmo)." + nl
                      + "4. Arraste este zip para a janela do gerenciador. Ele mostra antes o que vai instalar." + nl
                    : "3. Instale as pastas da pasta mods deste zip na pasta mods ao lado do dirttown.exe (precisa do Mod Loader)." + nl)
                + (comLoader ? nl + "O Dirt Town Mod Loader vem na pasta ModLoader deste zip e o Gerenciador instala junto (version.dll ao lado do dirttown.exe)." + nl
                    + "Ele é de veilednet, licença MIT (arquivos de licença na mesma pasta). Se o antivírus reclamar do version.dll, é por causa do jeito que ele entra no jogo." + nl : "")
                + nl + "Os mods oficiais de quem hospeda chegam sozinhos na hora de entrar (download and join)." + nl;
        }

        const string LicencaLoader = "MIT License\r\n\r\nCopyright (c) 2026 veilednet\r\n\r\n" + TextoMIT;
        const string LicencaImGui = "The MIT License (MIT)\r\n\r\nCopyright (c) 2014-2026 Omar Cornut\r\n\r\n" + TextoMIT;
        const string TextoMIT =
            "Permission is hereby granted, free of charge, to any person obtaining a copy\r\n"
            + "of this software and associated documentation files (the \"Software\"), to deal\r\n"
            + "in the Software without restriction, including without limitation the rights\r\n"
            + "to use, copy, modify, merge, publish, distribute, sublicense, and/or sell\r\n"
            + "copies of the Software, and to permit persons to whom the Software is\r\n"
            + "furnished to do so, subject to the following conditions:\r\n\r\n"
            + "The above copyright notice and this permission notice shall be included in all\r\n"
            + "copies or substantial portions of the Software.\r\n\r\n"
            + "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR\r\n"
            + "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,\r\n"
            + "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE\r\n"
            + "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER\r\n"
            + "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,\r\n"
            + "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE\r\n"
            + "SOFTWARE.\r\n";

        // ------------------------------------------------------------------ executar
        public Execucao Executar(Plano p)
        {
            Execucao ex = new Execucao(); ex.N = this;
            if (JogoAberto()) throw new InvalidOperationException("O Dirt Town está aberto. Feche o jogo e tente de novo. Nada foi mudado.");
            List<Acao> feitas = new List<Acao>();
            Registrar("=== " + p.Titulo);
            try
            {
                foreach (Linha l in p.Linhas)
                {
                    if (!l.Marcada) continue;
                    foreach (Acao a in l.Acoes) { a.Fazer(ex); feitas.Add(a); }
                }
            }
            catch (Exception e)
            {
                for (int i = feitas.Count - 1; i >= 0; i--)
                {
                    try { feitas[i].Desfazer(ex); }
                    catch (Exception e2) { ex.Problemas.Add("Não consegui desfazer um passo: " + e2.Message); }
                }
                foreach (string f in ex.Feito) Registrar("  " + f);
                Registrar("  ERRO: " + e.Message + (ex.Problemas.Count == 0 ? " (tudo desfeito)" : ""));
                foreach (string pr in ex.Problemas) Registrar("  ATENÇÃO: " + pr);
                string dicaPermissao = e is UnauthorizedAccessException || e.InnerException is UnauthorizedAccessException
                    ? "\r\n\nO Windows não deixou mexer nessa pasta. Se for a pasta do jogo (Program Files), feche o gerenciador e abra com o botão direito > Executar como administrador. "
                      + "Nesse modo, arrastar para a janela não funciona: use o botão Instalar mods..."
                    : "";
                string msg = e.Message + dicaPermissao + (ex.Problemas.Count == 0
                    ? "\r\n\r\nO que já tinha sido feito foi desfeito: ficou tudo como antes."
                    : "\r\n\r\nATENCAO: " + string.Join("\r\n", ex.Problemas.ToArray()) + "\r\nVeja o registro.txt.");
                throw new InvalidOperationException(msg, e);
            }
            foreach (Acao a in p.Finais)
            {
                try { a.Fazer(ex); }
                catch (Exception e) { ex.Problemas.Add(e.Message); }
            }
            foreach (string f in ex.Feito) Registrar("  " + f);
            foreach (string pr in ex.Problemas) Registrar("  ATENÇÃO: " + pr);
            return ex;
        }
    }

    // =====================================================================================
    // Janela
    // =====================================================================================
    public static class Cores
    {
        public static readonly Color Verde = Color.FromArgb(46, 94, 43);
        public static readonly Color VerdeClaro = Color.FromArgb(226, 239, 218);
        public static readonly Color Fundo = Color.FromArgb(243, 244, 240);
        public static readonly Color Cinza = Color.FromArgb(110, 112, 108);
        public static readonly Color Oficial = Color.FromArgb(60, 130, 60);
        public static readonly Color Loader = Color.FromArgb(40, 100, 170);
        public static readonly Color Oficina = Color.FromArgb(120, 70, 160);
        public static readonly Color Desligado = Color.FromArgb(150, 150, 150);
        public static readonly Color Alerta = Color.FromArgb(214, 110, 20);
        public static readonly Color Protegido = Color.FromArgb(150, 40, 40);
    }

    public class FormPlano : Form
    {
        readonly Plano plano;
        readonly CheckedListBox lista = new CheckedListBox();

        public FormPlano(Plano p)
        {
            plano = p;
            Text = p.Titulo;
            Font = new Font("Segoe UI", 9.75f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(960, 560); MinimumSize = new Size(640, 380);
            BackColor = Color.White;
            ShowInTaskbar = false; MinimizeBox = false;

            Label topo = new Label();
            topo.Dock = DockStyle.Top; topo.Height = 30; topo.Padding = new Padding(12, 8, 12, 0);
            topo.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold); topo.Text = "Confira o que vai mudar";
            Label exp = new Label();
            exp.Dock = DockStyle.Top; exp.Padding = new Padding(12, 4, 12, 6); exp.AutoSize = false;
            exp.Text = (p.Explicacao ?? "") + "\r\nDesmarque o que NÃO quiser fazer.";
            exp.Height = 26 + 19 * (exp.Text.Split('\n').Length);
            lista.Dock = DockStyle.Fill; lista.CheckOnClick = true; lista.HorizontalScrollbar = true;
            lista.BorderStyle = BorderStyle.None; lista.IntegralHeight = false;
            lista.Font = new Font("Consolas", 9.75f);
            foreach (Linha l in p.Linhas) lista.Items.Add(l.Texto, l.Marcada);
            Panel moldura = new Panel(); moldura.Dock = DockStyle.Fill; moldura.Padding = new Padding(12, 2, 12, 6);
            moldura.Controls.Add(lista);

            TextBox avisos = new TextBox();
            if (p.Avisos.Count > 0)
            {
                avisos.Dock = DockStyle.Bottom; avisos.Multiline = true; avisos.ReadOnly = true; avisos.ScrollBars = ScrollBars.Vertical;
                avisos.Height = Math.Min(130, 24 + 18 * p.Avisos.Count); avisos.BackColor = Color.FromArgb(255, 246, 228);
                avisos.Text = "AVISOS:\r\n- " + string.Join("\r\n- ", p.Avisos.ToArray());
            }
            FlowLayoutPanel botoes = new FlowLayoutPanel();
            botoes.Dock = DockStyle.Bottom; botoes.Height = 52; botoes.FlowDirection = FlowDirection.RightToLeft; botoes.Padding = new Padding(8);
            Button cancelar = new Button(); cancelar.Text = "Cancelar"; cancelar.Size = new Size(110, 34); cancelar.DialogResult = DialogResult.Cancel;
            Button ok = new Button(); ok.Text = p.BotaoOk; ok.Size = new Size(140, 34); ok.DialogResult = DialogResult.OK;
            ok.BackColor = Cores.Verde; ok.ForeColor = Color.White; ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.Enabled = p.Linhas.Count > 0;
            lista.ItemCheck += (s, e) => BeginInvoke((Action)(() => { ok.Enabled = lista.CheckedItems.Count > 0; }));
            botoes.Controls.Add(cancelar); botoes.Controls.Add(ok);
            Label rodape = new Label(); rodape.AutoSize = true; rodape.ForeColor = Cores.Cinza; rodape.Padding = new Padding(0, 9, 20, 0);
            rodape.Text = "Nada é apagado: o que sai vai para backup_mods.";
            botoes.Controls.Add(rodape);
            AcceptButton = ok; CancelButton = cancelar;

            Controls.Add(moldura);
            if (p.Avisos.Count > 0) Controls.Add(avisos);
            Controls.Add(botoes);
            Controls.Add(exp);
            Controls.Add(topo);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            for (int i = 0; i < plano.Linhas.Count; i++) plano.Linhas[i].Marcada = lista.GetItemChecked(i);
            base.OnFormClosing(e);
        }
    }

    public class FormPacote : Form
    {
        readonly Nucleo n;
        readonly List<Grupo> grupos;
        readonly DataGridView grade = new DataGridView();
        readonly TextBox pasta = new TextBox();
        readonly CheckBox comGerenciador = new CheckBox();
        readonly CheckBox comLoader = new CheckBox();
        readonly Label resumo = new Label();

        public FormPacote(Nucleo nucleo, List<Grupo> todos)
        {
            n = nucleo;
            grupos = todos.Where(g => !g.NenhumLigado || g.MP == "single").ToList();
            Text = "Pacote para o amigo - jogar junto no multiplayer";
            Font = new Font("Segoe UI", 9.75f);
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1080, 680); MinimumSize = new Size(800, 480);
            BackColor = Color.White; ShowInTaskbar = false; MinimizeBox = false;

            Label topo = new Label(); topo.Dock = DockStyle.Top; topo.Height = 30; topo.Padding = new Padding(12, 8, 12, 0);
            topo.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold); topo.Text = "Escolha os mods que vocês vão usar juntos";
            Label exp = new Label(); exp.Dock = DockStyle.Top; exp.Height = 62; exp.Padding = new Padding(12, 4, 12, 0);
            exp.Text = "No zip vão os arquivos dos SEUS mods do Mod Loader (o jogo não passa esses sozinho) e, se marcado, o próprio Mod Loader. Os de outros autores vão na lista, com o nome e o link, "
                + "para o amigo baixar da fonte oficial. A lista também sai num .txt separado, para mandar no WhatsApp. Pode corrigir ou colar links na coluna Link.";

            grade.Dock = DockStyle.Fill; grade.AllowUserToAddRows = false; grade.AllowUserToDeleteRows = false; grade.RowHeadersVisible = false;
            grade.BackgroundColor = Color.White; grade.BorderStyle = BorderStyle.None; grade.SelectionMode = DataGridViewSelectionMode.CellSelect;
            grade.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None; grade.RowTemplate.Height = 26;
            DataGridViewCheckBoxColumn cIncluir = new DataGridViewCheckBoxColumn(); cIncluir.HeaderText = "Levar"; cIncluir.Width = 50;
            DataGridViewTextBoxColumn cNome = new DataGridViewTextBoxColumn(); cNome.HeaderText = "Mod"; cNome.Width = 300; cNome.ReadOnly = true;
            DataGridViewTextBoxColumn cMP = new DataGridViewTextBoxColumn(); cMP.HeaderText = "Multiplayer"; cMP.Width = 170; cMP.ReadOnly = true;
            DataGridViewTextBoxColumn cComo = new DataGridViewTextBoxColumn(); cComo.HeaderText = "Como vai para o amigo"; cComo.Width = 220; cComo.ReadOnly = true;
            DataGridViewTextBoxColumn cLink = new DataGridViewTextBoxColumn(); cLink.HeaderText = "Link (pode editar)"; cLink.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            grade.Columns.AddRange(new DataGridViewColumn[] { cIncluir, cNome, cMP, cComo, cLink });
            foreach (Grupo g in grupos)
            {
                int i = grade.Rows.Add(g.MP != "single" && !g.NenhumLigado, g.Nome, Nucleo.TextoMP(g.MP), Nucleo.ComoVai(g), g.Link);
                grade.Rows[i].Tag = g;
                if (Nucleo.ComoVai(g) == "Arquivos no zip") grade.Rows[i].Cells[3].Style.ForeColor = Cores.Verde;
                if (g.MP == "single") grade.Rows[i].DefaultCellStyle.ForeColor = Cores.Desligado;
            }
            grade.CurrentCellDirtyStateChanged += (s, e) => { if (grade.IsCurrentCellDirty) grade.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grade.CellValueChanged += (s, e) => Resumir();
            Panel moldura = new Panel(); moldura.Dock = DockStyle.Fill; moldura.Padding = new Padding(12, 0, 12, 6); moldura.Controls.Add(grade);

            Panel baixo = new Panel(); baixo.Dock = DockStyle.Bottom; baixo.Height = 138; baixo.Padding = new Padding(12, 6, 12, 8);
            Label lp = new Label(); lp.Text = "Salvar em:"; lp.AutoSize = true; lp.Location = new Point(12, 12);
            pasta.Location = new Point(90, 9); pasta.Width = 640; pasta.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
            pasta.Text = n.PastaPacotes;
            Button escolher = new Button(); escolher.Text = "Escolher pasta..."; escolher.Size = new Size(130, 28); escolher.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            Button abrir = new Button(); abrir.Text = "Abrir pasta"; abrir.Size = new Size(100, 28); abrir.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            escolher.Click += (s, e) =>
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = "Onde salvar os pacotes para o amigo";
                    if (Directory.Exists(pasta.Text)) d.SelectedPath = pasta.Text;
                    if (d.ShowDialog(this) == DialogResult.OK) pasta.Text = d.SelectedPath;
                }
            };
            abrir.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(pasta.Text); Process.Start("explorer.exe", "\"" + pasta.Text + "\""); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
            };
            comGerenciador.Text = "Levar o Gerenciador junto no zip (o amigo instala arrastando, igual a você)";
            comGerenciador.AutoSize = true; comGerenciador.Location = new Point(90, 44); comGerenciador.Checked = true;
            comLoader.Text = "Levar o Dirt Town Mod Loader " + (n.VersaoLoader ?? "") + " (o amigo não precisa baixar do Nexus)";
            comLoader.AutoSize = true; comLoader.Location = new Point(90, 68);
            comLoader.Checked = n.LoaderInstalado; comLoader.Enabled = n.LoaderInstalado;
            if (!n.LoaderInstalado) comLoader.Text = "Levar o Dirt Town Mod Loader (não está instalado neste PC)";
            resumo.AutoSize = true; resumo.Location = new Point(90, 94); resumo.ForeColor = Cores.Cinza;
            Button copiar = new Button(); copiar.Text = "Copiar lista"; copiar.Size = new Size(120, 34); copiar.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Button criar = new Button(); criar.Text = "Criar pacote"; criar.Size = new Size(140, 34); criar.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            criar.BackColor = Cores.Verde; criar.ForeColor = Color.White; criar.FlatStyle = FlatStyle.Flat; criar.FlatAppearance.BorderSize = 0;
            Button fechar = new Button(); fechar.Text = "Fechar"; fechar.Size = new Size(100, 34); fechar.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            fechar.DialogResult = DialogResult.Cancel; CancelButton = fechar;
            baixo.Controls.AddRange(new Control[] { lp, pasta, escolher, abrir, comGerenciador, comLoader, resumo, copiar, criar, fechar });
            baixo.Resize += (s, e) =>
            {
                int w = baixo.ClientSize.Width;
                abrir.Location = new Point(w - 12 - abrir.Width, 7); escolher.Location = new Point(abrir.Left - 8 - escolher.Width, 7);
                pasta.Width = Math.Max(200, escolher.Left - 8 - pasta.Left);
                fechar.Location = new Point(w - 12 - fechar.Width, baixo.ClientSize.Height - 8 - fechar.Height);
                criar.Location = new Point(fechar.Left - 8 - criar.Width, fechar.Top); copiar.Location = new Point(criar.Left - 8 - copiar.Width, fechar.Top);
            };
            copiar.Click += (s, e) =>
            {
                GuardarLinks();
                List<Grupo> esc = Escolhidos();
                if (esc.Count == 0) return;
                Clipboard.SetText(n.TextoLista(esc, null, comLoader.Checked));
                MessageBox.Show(this, "Lista copiada. É só colar no WhatsApp.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            criar.Click += (s, e) => Criar();

            Controls.Add(moldura); Controls.Add(baixo); Controls.Add(exp); Controls.Add(topo);
            Resumir();
        }

        List<Grupo> Escolhidos()
        {
            List<Grupo> r = new List<Grupo>();
            foreach (DataGridViewRow row in grade.Rows)
                if (row.Cells[0].Value is bool && (bool)row.Cells[0].Value) r.Add((Grupo)row.Tag);
            return r;
        }

        void GuardarLinks()
        {
            grade.EndEdit();
            foreach (DataGridViewRow row in grade.Rows)
            {
                Grupo g = (Grupo)row.Tag;
                string l = Convert.ToString(row.Cells[4].Value ?? "").Trim();
                if (l != (g.Link ?? "")) { n.GravarLink(g, l); g.Link = l; }
            }
        }

        void Resumir()
        {
            List<Grupo> e = Escolhidos();
            int zip = e.Count(g => Nucleo.ComoVai(g) == "Arquivos no zip");
            resumo.Text = e.Count + " mod(s) escolhido(s): " + zip + " com arquivos no zip, " + (e.Count - zip) + " na lista.";
        }

        void Criar()
        {
            GuardarLinks();
            List<Grupo> esc = Escolhidos();
            if (esc.Count == 0) { MessageBox.Show(this, "Marque pelo menos um mod.", Text); return; }
            string destino = pasta.Text.Trim();
            if (destino.Length == 0) destino = Nucleo.PastaPacotesPadrao;
            Cursor = Cursors.WaitCursor;
            try
            {
                string zip = n.CriarPacote(esc, destino, comGerenciador.Checked ? Application.ExecutablePath : null, comLoader.Checked);
                if (!destino.Equals(n.PastaPacotes, StringComparison.OrdinalIgnoreCase)) n.GravarConfig("pasta_pacotes", destino);
                Cursor = Cursors.Default;
                if (MessageBox.Show(this, "Pacote criado:\r\n" + zip + "\r\n\r\nA lista também foi salva num .txt na mesma pasta.\r\n\r\nAbrir a pasta agora?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start("explorer.exe", "/select,\"" + zip + "\"");
            }
            catch (Exception ex)
            {
                Cursor = Cursors.Default;
                MessageBox.Show(this, "Não consegui criar o pacote: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    public class FormPrincipal : Form
    {
        readonly Nucleo n;
        readonly TabControl abas = new TabControl();
        readonly FlowLayoutPanel painelInstalados = NovoPainel(), painelOficina = NovoPainel(), painelBackups = NovoPainel();
        readonly TabPage abaInstalados = new TabPage(), abaOficina = new TabPage(), abaBackups = new TabPage();
        readonly Label status = new Label(), estadoJogo = new Label(), faixa = new Label(), dica = new Label();
        readonly Timer relogio = new Timer();
        readonly Dictionary<string, Image> fotos = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly List<Button> botoesQueMudam = new List<Button>();
        readonly ToolTip balao = new ToolTip();
        readonly Button botaoModoMP = new Button();
        List<Grupo> gruposAtuais = new List<Grupo>();
        bool jogoAberto;

        static FlowLayoutPanel NovoPainel()
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.Dock = DockStyle.Fill; f.AutoScroll = true; f.FlowDirection = FlowDirection.TopDown; f.WrapContents = false;
            f.Padding = new Padding(8, 8, 8, 8); f.BackColor = Cores.Fundo;
            return f;
        }

        public FormPrincipal(Nucleo nucleo)
        {
            n = nucleo;
            Text = "Gerenciador de Mods do Dirt Town - Amigos do Farming";
            Font = new Font("Segoe UI", 9.75f);
            Size = new Size(1040, 780); MinimumSize = new Size(820, 560);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Cores.Fundo;
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel cabeca = new Panel(); cabeca.Dock = DockStyle.Top; cabeca.Height = 62; cabeca.BackColor = Cores.Verde;
            Label titulo = new Label(); titulo.Text = "Gerenciador de Mods do Dirt Town"; titulo.ForeColor = Color.White;
            titulo.Font = new Font("Segoe UI", 16f, FontStyle.Bold); titulo.AutoSize = true; titulo.Location = new Point(14, 6);
            Label sub = new Label(); sub.Text = "Amigos do Farming"; sub.ForeColor = Color.FromArgb(200, 225, 190);
            sub.Font = new Font("Segoe UI", 9.75f); sub.AutoSize = true; sub.Location = new Point(17, 38);
            estadoJogo.AutoSize = false; estadoJogo.Size = new Size(230, 30); estadoJogo.TextAlign = ContentAlignment.MiddleCenter;
            estadoJogo.Font = new Font("Segoe UI", 9.75f, FontStyle.Bold); estadoJogo.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            estadoJogo.Location = new Point(cabeca.Width - 245, 16);
            cabeca.Controls.Add(titulo); cabeca.Controls.Add(sub); cabeca.Controls.Add(estadoJogo);
            cabeca.Resize += (s, e) => estadoJogo.Left = cabeca.Width - estadoJogo.Width - 14;

            status.Dock = DockStyle.Top; status.Height = 28; status.Padding = new Padding(14, 6, 8, 0);
            status.ForeColor = Cores.Cinza; status.BackColor = Color.White;

            faixa.Dock = DockStyle.Top; faixa.Height = 34; faixa.TextAlign = ContentAlignment.MiddleCenter;
            faixa.BackColor = Cores.Alerta; faixa.ForeColor = Color.White; faixa.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            faixa.Text = "O Dirt Town está aberto. Feche o jogo para instalar, desinstalar, restaurar ou ligar/desligar.";
            faixa.Visible = false;

            FlowLayoutPanel barra = new FlowLayoutPanel(); barra.Dock = DockStyle.Top; barra.Height = 48;
            barra.AutoSize = true; barra.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            barra.Padding = new Padding(10, 8, 10, 4); barra.BackColor = Cores.Fundo;
            Button instalar = Botao("Instalar mods...", 140, true);
            instalar.Tag = "fixo";
            instalar.Click += (s, e) => EscolherEInstalar();
            botoesQueMudam.Add(instalar);
            Button atualizar = Botao("Atualizar lista", 120, false); atualizar.Click += (s, e) => Recarregar();
            Button pastaBk = Botao("Pasta de backups", 135, false);
            pastaBk.Click += (s, e) => { Directory.CreateDirectory(n.Backups); AbrirPasta(n.Backups); };
            Button reg = Botao("Registro", 90, false);
            reg.Click += (s, e) =>
            {
                string r = Path.Combine(n.Dados, "registro.txt");
                if (File.Exists(r)) Process.Start("notepad.exe", "\"" + r + "\"");
                else MessageBox.Show(this, "Ainda não há nada no registro.", Text);
            };
            dica.AutoSize = true; dica.Padding = new Padding(10, 8, 0, 0); dica.ForeColor = Cores.Cinza;
            dica.Text = "ou arraste zips e pastas de mods para esta janela";
            Button pacote = Botao("Pacote para o amigo", 160, false);
            pacote.Click += (s, e) => AbrirPacote();
            botaoModoMP.Size = new Size(170, 32); botaoModoMP.Margin = new Padding(0, 0, 8, 0); botaoModoMP.FlatStyle = FlatStyle.Flat;
            botaoModoMP.Cursor = Cursors.Hand; botaoModoMP.Tag = "fixo";
            botaoModoMP.Click += (s, e) => Rodar(n.PlanoModoMultiplayer(gruposAtuais, !n.ModoMPLigado));
            botoesQueMudam.Add(botaoModoMP);
            foreach (Control x in new Control[] { instalar, atualizar, pastaBk, reg, pacote, botaoModoMP }) x.Margin = new Padding(0, 0, 8, 6);
            barra.Controls.AddRange(new Control[] { instalar, atualizar, pastaBk, reg, pacote, botaoModoMP, dica });

            abaInstalados.Controls.Add(painelInstalados); abaOficina.Controls.Add(painelOficina); abaBackups.Controls.Add(painelBackups);
            abas.TabPages.AddRange(new TabPage[] { abaInstalados, abaOficina, abaBackups });
            abas.Dock = DockStyle.Fill; abas.Padding = new Point(14, 5);
            foreach (FlowLayoutPanel f in new FlowLayoutPanel[] { painelInstalados, painelOficina, painelBackups })
            {
                FlowLayoutPanel ff = f;
                ff.Resize += (s, e) => AjustarLargura(ff);
            }

            Controls.Add(abas);
            Controls.Add(barra);
            Controls.Add(faixa);
            Controls.Add(status);
            Controls.Add(cabeca);

            LigarArrastar(this);

            relogio.Interval = 2000;
            relogio.Tick += (s, e) => ConferirJogo(false);
            relogio.Start();
            ConferirJogo(true);
            Recarregar();
        }

        // O Windows entrega o "soltar" ao controle que esta embaixo do mouse: todos precisam aceitar.
        readonly HashSet<Control> aceitamArrastar = new HashSet<Control>();
        void LigarArrastar(Control c)
        {
            if (aceitamArrastar.Add(c))
            {
                c.AllowDrop = true;
                c.DragEnter += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; dica.Text = "Solte para instalar"; dica.ForeColor = Cores.Verde; }
                };
                c.DragLeave += (s, e) => { dica.Text = "ou arraste zips e pastas de mods para esta janela"; dica.ForeColor = Cores.Cinza; };
                c.DragDrop += (s, e) =>
                {
                    dica.Text = "ou arraste zips e pastas de mods para esta janela"; dica.ForeColor = Cores.Cinza;
                    string[] itens = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (itens != null && itens.Length > 0) BeginInvoke((Action)(() => Instalar(itens)));
                };
                c.Disposed += (s, e) => aceitamArrastar.Remove(c);
            }
            foreach (Control f in c.Controls) LigarArrastar(f);
        }

        static Button Botao(string texto, int largura, bool destaque)
        {
            Button b = new Button(); b.Text = texto; b.Size = new Size(largura, 32); b.Margin = new Padding(0, 0, 8, 0);
            b.FlatStyle = FlatStyle.Flat; b.Cursor = Cursors.Hand;
            if (destaque) { b.BackColor = Cores.Verde; b.ForeColor = Color.White; b.FlatAppearance.BorderSize = 0; }
            else { b.BackColor = Color.White; b.FlatAppearance.BorderColor = Color.FromArgb(200, 202, 196); }
            return b;
        }

        void ConferirJogo(bool forcar)
        {
            bool aberto = n.JogoAberto();
            if (aberto == jogoAberto && !forcar) return;
            jogoAberto = aberto;
            faixa.Visible = aberto;
            estadoJogo.Text = aberto ? "JOGO ABERTO" : "Jogo fechado";
            estadoJogo.BackColor = aberto ? Cores.Alerta : Color.FromArgb(70, 120, 66);
            estadoJogo.ForeColor = Color.White;
            foreach (Button b in botoesQueMudam) if (!b.IsDisposed) b.Enabled = !aberto && !"x".Equals(b.Tag);
            if (!aberto && !forcar) Recarregar();   // o jogo fecha e regrava o settings: le de novo
        }

        void AjustarLargura(FlowLayoutPanel f)
        {
            int w = f.ClientSize.Width - f.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 6;
            if (w < 300) return;
            f.SuspendLayout();
            foreach (Control c in f.Controls) c.Width = w;
            f.ResumeLayout();
        }

        void Recarregar()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                List<Parte> partes = n.LerPartes();
                List<Grupo> grupos = n.Agrupar(partes);
                List<EntradaBackup> backups = n.LerBackups();

                string loader = !n.LoaderInstalado ? "Mod Loader: não instalado" : "Mod Loader " + (n.VersaoLoader ?? "(versão desconhecida)");
                string jogo = n.VersaoJogo != null ? "Dirt Town " + n.VersaoJogo + " (" + n.BuildJogo + ")" : "Dirt Town";
                status.Text = jogo + "     |     " + loader + "     |     Perfil " + Path.GetFileName(n.Perfil ?? "?")
                    + (n.ModoMPLigado ? "     |     MODO MULTIPLAYER LIGADO" : "");
                gruposAtuais = grupos;
                bool mp = n.ModoMPLigado;
                botaoModoMP.Text = mp ? "Sair do modo multiplayer" : "Modo multiplayer";
                botaoModoMP.BackColor = mp ? Cores.Alerta : Color.White;
                botaoModoMP.ForeColor = mp ? Color.White : Color.Black;
                botaoModoMP.FlatAppearance.BorderColor = mp ? Cores.Alerta : Color.FromArgb(200, 202, 196);
                balao.SetToolTip(botaoModoMP, mp ? "Liga de novo os mods que o modo multiplayer desligou." : "Desliga de uma vez os mods marcados como SÓ SINGLE-PLAYER.");

                botoesQueMudam.RemoveAll(b => b.Tag == null || !"fixo".Equals(b.Tag));
                Limpar(painelInstalados); Limpar(painelOficina); Limpar(painelBackups);

                List<Grupo> locais = grupos.Where(g => !g.Oficina).ToList();
                List<Grupo> oficina = grupos.Where(g => g.Oficina).ToList();
                abaInstalados.Text = "Instalados (" + locais.Count + ")";
                abaOficina.Text = "Oficina da Steam (" + oficina.Count + ")";
                abaBackups.Text = "Desinstalados / backups (" + backups.Count + ")";

                painelInstalados.Controls.Add(Nota("Oficial = pasta mods do perfil (AppData).  Mod Loader = pasta mods ao lado do dirttown.exe.  Mods com duas partes aparecem num cartão só."));
                foreach (Grupo g in locais) painelInstalados.Controls.Add(CartaoMod(g));
                painelOficina.Controls.Add(Nota("Estes vêm da Oficina da Steam. Para tirar de vez, cancele a inscrição na página da Steam (apagar a pasta não adianta: a Steam baixa de novo). Desligar usa a mesma lista da tela MODS do jogo."));
                foreach (Grupo g in oficina) painelOficina.Controls.Add(CartaoMod(g));
                painelBackups.Controls.Add(Nota(backups.Count == 0 ? "Nenhum backup ainda. Tudo que for desinstalado ou substituído aparece aqui." : "Cada linha é uma pasta em backup_mods. RESTAURAR devolve as pastas para o jogo."));
                foreach (EntradaBackup e in backups) painelBackups.Controls.Add(CartaoBackup(e));
                foreach (FlowLayoutPanel f in new FlowLayoutPanel[] { painelInstalados, painelOficina, painelBackups }) { AjustarLargura(f); LigarArrastar(f); }
                ConferirJogo(true);
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Erro ao ler os mods: " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Cursor = Cursors.Default; }
        }

        static void Limpar(FlowLayoutPanel f)
        {
            f.SuspendLayout();
            List<Control> velhos = f.Controls.Cast<Control>().ToList();
            f.Controls.Clear();
            foreach (Control c in velhos) c.Dispose();
            f.ResumeLayout();
        }

        static Label Nota(string texto)
        {
            Label l = new Label(); l.Text = texto; l.AutoSize = false; l.Height = 40; l.Width = 900;
            l.ForeColor = Cores.Cinza; l.Padding = new Padding(4, 2, 4, 0); l.Margin = new Padding(0, 0, 0, 4);
            return l;
        }

        Image Foto(string caminho)
        {
            if (caminho == null) return null;
            Image img;
            if (fotos.TryGetValue(caminho, out img)) return img;
            try
            {
                using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(caminho)))
                using (Image orig = Image.FromStream(ms))
                {
                    int w = 192, h = 108;
                    Bitmap b = new Bitmap(w, h);
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.Clear(Color.FromArgb(225, 228, 220));
                        double esc = Math.Min((double)w / orig.Width, (double)h / orig.Height);
                        int dw = (int)(orig.Width * esc), dh = (int)(orig.Height * esc);
                        g.DrawImage(orig, (w - dw) / 2, (h - dh) / 2, dw, dh);
                    }
                    img = b;
                }
            }
            catch { img = null; }
            fotos[caminho] = img;
            return img;
        }

        Panel CartaoBase(string fotoCaminho, out Panel texto, out FlowLayoutPanel botoes)
        {
            Panel c = new Panel(); c.Height = 124; c.Width = 900; c.BackColor = Color.White; c.Margin = new Padding(0, 0, 0, 8);
            c.Paint += (s, e) => { using (Pen p = new Pen(Color.FromArgb(214, 216, 210))) e.Graphics.DrawRectangle(p, 0, 0, c.Width - 1, c.Height - 1); };
            PictureBox pb = new PictureBox(); pb.Location = new Point(8, 8); pb.Size = new Size(192, 108);
            pb.SizeMode = PictureBoxSizeMode.CenterImage; pb.BackColor = Color.FromArgb(225, 228, 220);
            pb.Image = Foto(fotoCaminho);
            if (pb.Image == null)
                pb.Paint += (s, e) => TextRenderer.DrawText(e.Graphics, "sem foto", Font, pb.ClientRectangle, Cores.Cinza,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            botoes = new FlowLayoutPanel(); botoes.Dock = DockStyle.Right; botoes.Width = 150; botoes.FlowDirection = FlowDirection.TopDown;
            botoes.Padding = new Padding(0, 8, 10, 0); botoes.WrapContents = false;
            texto = new Panel(); texto.Dock = DockStyle.Fill; texto.Padding = new Padding(212, 8, 8, 6);
            c.Controls.Add(texto); c.Controls.Add(botoes); c.Controls.Add(pb);
            pb.BringToFront();
            return c;
        }

        static FlowLayoutPanel NovasEtiquetas()
        {
            FlowLayoutPanel t = new FlowLayoutPanel(); t.WrapContents = false; t.Location = new Point(212, 36);
            t.AutoSize = true; t.AutoSizeMode = AutoSizeMode.GrowAndShrink; t.Size = new Size(10, 10); t.Margin = Padding.Empty;
            return t;
        }

        static Label Etiqueta(string texto, Color cor)
        {
            Label l = new Label(); l.Text = texto; l.AutoSize = true; l.BackColor = cor; l.ForeColor = Color.White; l.UseMnemonic = false;
            l.Font = new Font("Segoe UI", 8.25f, FontStyle.Bold); l.Padding = new Padding(4, 1, 4, 1); l.Margin = new Padding(0, 0, 6, 0);
            return l;
        }

        Label EtiquetaMP(Grupo g)
        {
            Color cor = g.MP == "single" ? Color.FromArgb(120, 60, 60) : g.MP == "naotestado" ? Cores.Alerta
                : g.MP == "steam" ? Cores.Oficina : Color.FromArgb(30, 120, 90);
            Label l = Etiqueta(Nucleo.TextoMP(g.MP) + "  \u25BE", cor);
            l.Cursor = Cursors.Hand;
            balao.SetToolTip(l, Nucleo.ExplicaMP(g.MP) + (g.MPMarcadoAMao ? "\r\n(marcado por você)" : "\r\n(sugestão automática)") + "\r\nClique para mudar.");
            l.Click += (s, e) =>
            {
                ContextMenuStrip m = new ContextMenuStrip();
                m.Items.Add(new ToolStripLabel("Multiplayer de " + g.Nome) { ForeColor = Cores.Cinza });
                m.Items.Add(new ToolStripSeparator());
                foreach (string op in Nucleo.OpcoesMP)
                {
                    string o = op;
                    ToolStripMenuItem it = new ToolStripMenuItem(Nucleo.TextoMP(o) + "   -   " + Nucleo.ExplicaMP(o));
                    it.Checked = g.MP == o;
                    it.Click += (s2, e2) => { n.MarcarMultiplayer(g, o); Recarregar(); };
                    m.Items.Add(it);
                }
                m.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem auto = new ToolStripMenuItem("Voltar para a sugestão automática");
                auto.Enabled = g.MPMarcadoAMao;
                auto.Click += (s2, e2) => { n.MarcarMultiplayer(g, null); Recarregar(); };
                m.Items.Add(auto);
                m.Show(l, new Point(0, l.Height));
            };
            return l;
        }

        void AbrirPacote()
        {
            using (FormPacote f = new FormPacote(n, gruposAtuais)) f.ShowDialog(this);
        }

        Button BotaoCartao(string texto, bool muda, Color? cor, EventHandler clique)
        {
            Button b = new Button(); b.Text = texto; b.Size = new Size(136, 30); b.Margin = new Padding(0, 0, 0, 5);
            b.FlatStyle = FlatStyle.Flat; b.Cursor = Cursors.Hand; b.BackColor = Color.White;
            b.FlatAppearance.BorderColor = cor ?? Color.FromArgb(200, 202, 196);
            if (cor.HasValue) b.ForeColor = cor.Value;
            b.Click += clique;
            if (muda) { botoesQueMudam.Add(b); b.Enabled = !jogoAberto; }
            return b;
        }

        Control CartaoMod(Grupo g)
        {
            Panel texto; FlowLayoutPanel botoes;
            Panel c = CartaoBase(g.Foto, out texto, out botoes);

            Label nome = new Label(); nome.Text = g.Nome; nome.AutoSize = true; nome.AutoEllipsis = true;
            nome.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold); nome.Location = new Point(212, 8); nome.MaximumSize = new Size(560, 24);
            FlowLayoutPanel tags = NovasEtiquetas();
            foreach (Parte p in g.Partes.GroupBy(x => x.Tipo).Select(x => x.First()))
                tags.Controls.Add(Etiqueta(p.Tipo.ToUpperInvariant(), p.Onde == Local.Oficina ? Cores.Oficina : p.Oficial ? Cores.Oficial : Cores.Loader));
            if (g.NenhumLigado) tags.Controls.Add(Etiqueta("DESLIGADO", Cores.Desligado));
            else if (!g.TodosLigados) tags.Controls.Add(Etiqueta("PARTE DESLIGADA", Cores.Desligado));
            if (g.Protegido) tags.Controls.Add(Etiqueta("PROTEGIDO", Cores.Protegido));
            if (g.ForaDaVersao) tags.Controls.Add(Etiqueta("FEITO PARA OUTRA VERSÃO DO JOGO", Cores.Alerta));
            tags.Controls.Add(EtiquetaMP(g));
            Label info = new Label(); info.AutoSize = true; info.Location = new Point(212, 60); info.MaximumSize = new Size(600, 20);
            info.Text = "Autor: " + g.Autor + "     Versão: " + g.Versao;
            Label partes = new Label(); partes.AutoSize = false; partes.Location = new Point(212, 82); partes.Size = new Size(560, 36);
            partes.ForeColor = Cores.Cinza; partes.Font = new Font("Segoe UI", 8.25f); partes.AutoEllipsis = true;
            if (g.Oficina) partes.Text = "Oficina da Steam, item " + g.Partes[0].NomePasta + "   (id " + g.Partes[0].Id + ")";
            else partes.Text = (g.Partes.Count > 1 ? g.Partes.Count + " partes: " : "Pasta: ")
                + string.Join("  |  ", g.Partes.Select(p => p.Rotulo + (p.Ligado ? "" : " (desligada)") + (g.Partes.Count > 1 && p.Versao != null ? " v" + p.Versao : "")).ToArray());
            texto.Controls.AddRange(new Control[] { nome, tags, info, partes });
            foreach (Label x in new Label[] { nome, info, partes }) x.UseMnemonic = false;
            texto.Resize += (s, e) => { partes.Width = Math.Max(200, texto.Width - 220); nome.MaximumSize = new Size(Math.Max(200, texto.Width - 220), 24); };
            balao.SetToolTip(partes, string.Join("\r\n", g.Partes.Select(p => p.Rotulo + "  ->  " + p.Pasta).ToArray()));

            if (g.Protegido)
            {
                Button dest = BotaoCartao("Destravar", false, Cores.Protegido, (s, e) =>
                {
                    if (MessageBox.Show(this, g.Nome + " está protegido para não ser mexido sem querer.\r\n\r\nDestravar só até fechar o gerenciador?",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    foreach (Parte p in g.Partes) n.Destravados.Add(p.NomeBase);
                    Recarregar();
                });
                botoes.Controls.Add(dest);
            }
            else
            {
                bool ligar = !g.TodosLigados;
                botoes.Controls.Add(BotaoCartao(ligar ? "Ligar" : "Desligar", true, ligar ? Cores.Verde : (Color?)null, (s, e) => Rodar(n.PlanoLigar(g, ligar))));
                if (g.Oficina)
                    botoes.Controls.Add(BotaoCartao("Abrir na Steam", false, Cores.Oficina, (s, e) => AbrirSteam(g.Partes[0].NomePasta)));
                else
                    botoes.Controls.Add(BotaoCartao("Desinstalar", true, Color.FromArgb(170, 50, 40), (s, e) => Rodar(n.PlanoDesinstalar(g))));
            }
            botoes.Controls.Add(BotaoCartao("Abrir pasta", false, null, (s, e) => AbrirPasta(g.Partes[0].Pasta)));
            if (g.NenhumLigado) foreach (Control x in new Control[] { nome, info }) x.ForeColor = Cores.Desligado;
            return c;
        }

        Control CartaoBackup(EntradaBackup e)
        {
            Panel texto; FlowLayoutPanel botoes;
            Panel c = CartaoBase(e.Foto, out texto, out botoes);
            Label nome = new Label(); nome.Text = e.Nome; nome.AutoSize = true; nome.AutoEllipsis = true;
            nome.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold); nome.Location = new Point(212, 8); nome.MaximumSize = new Size(560, 24);
            FlowLayoutPanel tags = NovasEtiquetas();
            tags.Controls.Add(Etiqueta(e.Motivo.ToUpperInvariant(), Cores.Cinza));
            Label info = new Label(); info.AutoSize = true; info.Location = new Point(212, 60);
            info.Text = "Guardado em " + e.Data + "     Pasta: backup_mods\\" + e.Carimbo;
            Label partes = new Label(); partes.AutoSize = false; partes.Location = new Point(212, 82); partes.Size = new Size(560, 36);
            partes.ForeColor = Cores.Cinza; partes.Font = new Font("Segoe UI", 8.25f); partes.AutoEllipsis = true;
            partes.Text = (e.Partes.Count > 1 ? e.Partes.Count + " partes: " : "Pasta: ")
                + string.Join("  |  ", e.Partes.Select(p => (p.Onde == Local.Jogo ? "jogo\\" : "perfil\\") + p.NomePasta + (p.Versao != null ? " v" + p.Versao : "")).ToArray());
            texto.Controls.AddRange(new Control[] { nome, tags, info, partes });
            foreach (Label x in new Label[] { nome, info, partes }) x.UseMnemonic = false;
            texto.Resize += (s, ev) => { partes.Width = Math.Max(200, texto.Width - 220); nome.MaximumSize = new Size(Math.Max(200, texto.Width - 220), 24); };
            botoes.Controls.Add(BotaoCartao("Restaurar", true, Cores.Verde, (s, ev) => Rodar(n.PlanoRestaurar(e))));
            botoes.Controls.Add(BotaoCartao("Abrir pasta", false, null, (s, ev) => AbrirPasta(e.Pasta)));
            return c;
        }

        void AbrirPasta(string p)
        {
            try { Process.Start("explorer.exe", "\"" + p + "\""); } catch (Exception e) { MessageBox.Show(this, e.Message, Text); }
        }

        void AbrirSteam(string idOficina)
        {
            try { Process.Start("steam://url/CommunityFilePage/" + idOficina); }
            catch
            {
                try { Process.Start("https://steamcommunity.com/sharedfiles/filedetails/?id=" + idOficina); }
                catch (Exception e) { MessageBox.Show(this, e.Message, Text); }
            }
        }

        void EscolherEInstalar()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Escolha os zips dos mods do Dirt Town";
                d.Filter = "Mods (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar|Todos os arquivos|*.*";
                d.Multiselect = true;
                string down = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (Directory.Exists(down)) d.InitialDirectory = down;
                if (d.ShowDialog(this) == DialogResult.OK) Instalar(d.FileNames);
            }
        }

        void Instalar(string[] itens)
        {
            if (n.JogoAberto()) { MessageBox.Show(this, "O Dirt Town está aberto. Feche o jogo e arraste de novo.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            Plano p;
            Cursor = Cursors.WaitCursor;
            try { p = n.PlanoInstalar(itens); }
            catch (Exception e) { MessageBox.Show(this, "Não consegui preparar a instalação: " + e.Message, Text); return; }
            finally { Cursor = Cursors.Default; }
            try { Rodar(p); }
            finally { if (p.Limpeza != null) p.Limpeza(); }
        }

        void Rodar(Plano p)
        {
            if (p.Linhas.Count == 0)
            {
                MessageBox.Show(this, p.Avisos.Count > 0 ? string.Join("\r\n\r\n", p.Avisos.ToArray()) : "Nada a fazer.", p.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (FormPlano f = new FormPlano(p))
                if (f.ShowDialog(this) != DialogResult.OK) return;
            if (!p.Linhas.Any(l => l.Marcada)) return;
            Cursor = Cursors.WaitCursor;
            try
            {
                Execucao ex = n.Executar(p);
                string msg = "Pronto.";
                if (ex.Problemas.Count > 0) msg += "\r\n\r\nAtencao:\r\n- " + string.Join("\r\n- ", ex.Problemas.ToArray());
                msg += "\r\n\r\nTudo ficou anotado no registro.";
                Cursor = Cursors.Default;
                MessageBox.Show(this, msg, p.Titulo, MessageBoxButtons.OK, ex.Problemas.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            catch (Exception e)
            {
                Cursor = Cursors.Default;
                MessageBox.Show(this, e.Message, p.Titulo, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Cursor = Cursors.Default; Recarregar(); }
        }
    }

    public static class Programa
    {
        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Nucleo n = Nucleo.Abrir(args);
            if (n.Erro != null)
            {
                MessageBox.Show(n.Erro, "Gerenciador de Mods do Dirt Town", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Application.Run(new FormPrincipal(n));
        }
    }
}
