"""Script de exemplo para o ScriptDock: escreve em stdout e stderr e sai com o código pedido."""
import sys
import time

code = int(sys.argv[1]) if len(sys.argv) > 1 else 0
for i in range(5):
    print(f"[{i + 1}/5] processando lote...", flush=True)
    time.sleep(1)
print("aviso: exemplo de mensagem em stderr", file=sys.stderr)
print(f"fim, exit code {code}")
sys.exit(code)
