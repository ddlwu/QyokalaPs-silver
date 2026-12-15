'use strict';
const form=document.querySelector('#login-form');
const start=document.querySelector('#start');
const status=document.querySelector('#status');
const profile=document.querySelector('#profile');
function show(account){
  document.querySelector('#welcome').textContent=`Welcome, ${account.username}`;
  document.querySelector('#role').textContent=account.role_id;
  document.querySelector('#mode').textContent=account.tutorial==='skip'?'Skipped':'Enabled';
  form.hidden=true;profile.hidden=false;
}
form.addEventListener('submit',async event=>{
  event.preventDefault();if(start.disabled)return;
  start.disabled=true;status.textContent='Opening your profile…';
  const fields=new FormData(form);
  try{
    const response=await fetch('/api/login',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify({username:fields.get('username'),password:fields.get('password'),tutorial:fields.get('tutorial')})});
    const data=await response.json();
    if(!response.ok)throw new Error(data.error||'Login could not be completed.');
    form.querySelector('#password').value='';show(data.account);
  }catch(error){status.textContent=error.message;}
  finally{start.disabled=false;}
});
document.querySelector('#signout').addEventListener('click',async()=>{
  const response=await fetch('/api/logout',{method:'POST',credentials:'same-origin'});
  if(!response.ok){document.querySelector('.integration').textContent='Could not sign out. Please retry.';return;}
  profile.hidden=true;form.hidden=false;status.textContent='';document.querySelector('#username').focus();
});
fetch('/api/profile',{credentials:'same-origin'}).then(async response=>{if(response.ok)show((await response.json()).account);}).catch(()=>{});
