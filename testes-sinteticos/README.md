# Testes sintéticos do CorreioX 0.3.1

Compilam os arquivos puros reais da árvore (sem WinRT) e exercitam, com
armazenamento simulado: guarda de leitura, quarentena de evidência
ilegível, rotação de journal, coalescência de checkpoint
(EnteredBackground+Suspending, Suspending sozinho, estado sujo, falha),
processo morto simulado, retomada sem duplicar, duplicata/lápide, lote
adaptativo e contagem de gravações de arquivo (antes/depois).

Não entram no pacote do app e não provam nada no Lumia real: provam a
lógica. O reteste no aparelho segue `docs/roteiro-de-teste.md`.

Uso (precisa do SDK .NET 8 ou mais novo):

```powershell
cd testes-sinteticos
dotnet run -c Release
```

Sai com código diferente de zero se algo falhar.
