const fs=require('fs'),vm=require('vm'),assert=require('assert');
const html=fs.readFileSync(require('path').join(__dirname,'../index.html'),'utf8');
const scripts=[...html.matchAll(/<script(?:\s[^>]*)?>([\s\S]*?)<\/script>/gi)].map(x=>x[1]).filter(x=>x.trim());
for(const s of scripts)new vm.Script(s);
const ctx=vm.createContext({});for(const n of ['calcIMC','categoriaIMC']){const i=html.indexOf('function '+n+'(');const j=html.indexOf('\n}',i)+2;vm.runInContext(html.slice(i,j),ctx);}
let count=0;for(const [p,a,v] of [[60,170,20.76],[80,180,24.69],[75,160,29.30],[100,200,25]]){assert.equal(+ctx.calcIMC(p,a).toFixed(2),v);count++;}for(const [p,a] of [[60,1.7],[60,0],[0,170],[60,261],[401,170],[NaN,170]]){assert.equal(ctx.calcIMC(p,a),null);count++;}assert.equal(ctx.categoriaIMC(25).label,'Sobrepeso');count++;console.log(`${count}/11 verificações IMC aprovadas; ${scripts.length} scripts inline com sintaxe válida.`);
