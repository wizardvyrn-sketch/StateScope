"""S-6 target: a single Tk window, started with python.exe (a console program)."""
import tkinter as tk

root = tk.Tk()
root.title("S6 Target")
root.geometry("240x80+0+0")
tk.Label(root, text="S-6 target").pack()
root.mainloop()
