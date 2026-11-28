import io

p = r"C:\Users\ayano\Documents\deepseek-harness\default-workspace\README.md"
s = io.open(p, encoding="utf-8").read()
s = s.replace("（40 项：按钮点击", "（34 项：按钮点击")
s = s.replace("ClickTest/                  40 项", "ClickTest/                  34 项")
io.open(p, "w", encoding="utf-8", newline="\n").write(s)
print("ok")
