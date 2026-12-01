"""Print the fields a browser would submit for a form, as curl --form-string arguments (NUL separated).

usage: python formfields.py page.html <action-substring> [name=value ...]
Overrides replace all values of that field; name= (empty) removes nothing but sets ''.
"""
import sys
from html.parser import HTMLParser


class FormParser(HTMLParser):
    def __init__(self, action):
        super().__init__(convert_charrefs=True)
        self.action, self.inform, self.fields = action, False, []
        self.select, self.textarea, self.text = None, None, ""
        self.options = []

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag == "form":
            self.inform = self.action in (a.get("action") or "")
        if not self.inform:
            return
        if tag == "input":
            t = (a.get("type") or "text").lower()
            if t in ("file", "submit", "button", "image", "reset"):
                return
            if t in ("checkbox", "radio") and "checked" not in a:
                return
            if a.get("name"):
                self.fields.append((a["name"], a.get("value", "on" if t in ("checkbox", "radio") else "")))
        elif tag == "select":
            self.select, self.options = a.get("name"), []
        elif tag == "option" and self.select:
            self.options.append((a.get("value", ""), "selected" in a))
        elif tag == "textarea":
            self.textarea, self.text = a.get("name"), ""

    def handle_data(self, data):
        if self.textarea:
            self.text += data

    def handle_endtag(self, tag):
        if tag == "form":
            self.inform = False
        elif tag == "select" and self.select:
            chosen = [v for v, s in self.options if s] or [v for v, _ in self.options[:1]]
            for v in chosen:
                self.fields.append((self.select, v))
            self.select = None
        elif tag == "textarea" and self.textarea:
            self.fields.append((self.textarea, self.text))
            self.textarea = None


html = open(sys.argv[1], encoding="utf-8").read()
p = FormParser(sys.argv[2])
p.feed(html)
fields = p.fields
for o in sys.argv[3:]:
    name, value = o.split("=", 1)
    fields = [(n, v) for n, v in fields if n != name] + [(name, value)]
out = []
for n, v in fields:
    out += ["--form-string", f"{n}={v}"]
sys.stdout.write("\0".join(out))
